using System.Globalization;
using LUMOS.UI;
using LUMOS.Core;

namespace LUMOS.Shell;

internal enum SplitLayoutMode
{
    Vertical = 0,   // Top / Bottom
    Horizontal = 1  // Left / Right
}

/// <summary>
/// LUMUI 1.0 Split-Screen Multitasking Manager for LUMOS OS.
/// Supports instant Vertical (Top/Bottom) ↔ Horizontal (Left/Right) layout cycling,
/// draggable interactive split divider with 25%–75% resizing (33/50/67% magnetic snap detents
/// and drag-past-edge to expand one app full-screen), drag-header-to-swap, one-tap Swap &amp; Expand,
/// LUMUI-native App Picker, and full 2D sub-viewport touch/scroll/keyboard isolation.
/// </summary>
internal sealed class LumosSplitScreenHost : IDisposable
{
    private readonly LiteShellRuntime _rt;
    private readonly FramebufferCanvas _paneAFb = new();
    private readonly FramebufferCanvas _paneBFb = new();
    private readonly List<HitBox> _paneAHits = [];
    private readonly List<HitBox> _paneBHits = [];

    private Boolean _active;
    private SplitLayoutMode _layoutMode = SplitLayoutMode.Vertical;
    private Single _splitRatio = 0.5f; // 0.25 .. 0.75 (Pane A share)
    private String _paneAAppId = "browser";
    private String _paneBAppId = "battery";
    private StandaloneAppHost? _paneAHost;
    private StandaloneAppHost? _paneBHost;
    private Int32 _focusedPane; // 0 = Pane A (Top/Left), 1 = Pane B (Bottom/Right)

    // Picker overlay (-1 = closed, 0 = choosing Pane A, 1 = choosing Pane B)
    private Int32 _pickerTargetPane = -1;
    private Int32 _pickerScrollPx;

    // Interactive divider resize drag
    private Boolean _draggingDivider;
    private Single _dragPreviewRatio = 0.5f;
    private Int32 _dividerDragStartPos;
    private Boolean _dividerMoved;

    // Live drag-header-to-swap state (-1 = idle, 0 = dragging Pane A, 1 = dragging Pane B)
    private Int32 _draggingPane = -1;
    private Int32 _dragStartX;
    private Int32 _dragStartY;
    private Int32 _dragCurX;
    private Int32 _dragCurY;
    private Boolean _dragMoved;

    // Cached 2D layout geometry from most recent frame
    private Int32 _availTop;
    private Int32 _availBot;
    private Int32 _hdrH;
    private Int32 _divThick;

    private Int32 _paneAHdrX, _paneAHdrY, _paneAHdrW, _paneAHdrH;
    private Int32 _paneAViewX, _paneAViewY, _paneAViewW, _paneAViewH;
    private Int32 _divX, _divY, _divW, _divH;
    private Int32 _paneBHdrX, _paneBHdrY, _paneBHdrW, _paneBHdrH;
    private Int32 _paneBViewX, _paneBViewY, _paneBViewW, _paneBViewH;
    private Int32 _divCenterAxis;
    private Int32 _activeScrollPane = -1;

    public Boolean IsActive => _active;
    public SplitLayoutMode LayoutMode => _layoutMode;
    public Single SplitRatio => _splitRatio;
    public Boolean IsDraggingPane => (_draggingPane >= 0 && _dragMoved) || (_draggingDivider && _dividerMoved);
    public Boolean IsPickerOpen => _pickerTargetPane >= 0;
    public String TopAppId => _paneAAppId;
    public String BottomAppId => _paneBAppId;

    public Boolean NeedsPeriodicTick =>
        _active && ((_paneAHost?.NeedsPeriodicTick ?? false) || (_paneBHost?.NeedsPeriodicTick ?? false));

    public LumosSplitScreenHost(LiteShellRuntime rt)
    {
        _rt = rt;
    }

    public void Enter(String? firstAppId, String? secondAppId)
    {
        String a = NormalizeSplitAppId(firstAppId, fallback: "browser");
        String b = NormalizeSplitAppId(secondAppId, fallback: a == "battery" ? "notes" : "battery");
        if (String.Equals(a, b, StringComparison.OrdinalIgnoreCase))
        {
            b = a == "notes" ? "battery" : "notes";
        }

        DisposeHosts();
        _paneAAppId = a;
        _paneBAppId = b;
        _paneAHost = new StandaloneAppHost(_paneAAppId, _rt);
        _paneBHost = new StandaloneAppHost(_paneBAppId, _rt);
        _layoutMode = _rt.Fb.IsLandscape ? SplitLayoutMode.Horizontal : SplitLayoutMode.Vertical;
        _splitRatio = 0.5f;
        _focusedPane = 0;
        _pickerTargetPane = -1;
        _pickerScrollPx = 0;
        _draggingPane = -1;
        _dragMoved = false;
        _draggingDivider = false;
        _dividerMoved = false;
        _active = true;
    }

    public void Exit()
    {
        _active = false;
        _pickerTargetPane = -1;
        _draggingPane = -1;
        _dragMoved = false;
        _draggingDivider = false;
        _dividerMoved = false;
        DisposeHosts();
    }

    private void GetRatioBounds(out Single minR, out Single maxR, out Single lowSnap, out Single highSnap)
    {
        if (_layoutMode == SplitLayoutMode.Horizontal && _rt.Fb.Width < _rt.Fb.Height)
        {
            minR = 0.38f;
            maxR = 0.62f;
            lowSnap = 0.40f;
            highSnap = 0.60f;
            return;
        }

        minR = 0.25f;
        maxR = 0.75f;
        lowSnap = 0.333f;
        highSnap = 0.667f;
    }

    public void ToggleLayoutMode()
    {
        if (!_active) return;
        _layoutMode = _layoutMode == SplitLayoutMode.Vertical
            ? SplitLayoutMode.Horizontal
            : SplitLayoutMode.Vertical;
        GetRatioBounds(out Single minR, out Single maxR, out _, out _);
        _splitRatio = Math.Clamp(_splitRatio, minR, maxR);
    }

    public void SetLayoutMode(SplitLayoutMode mode)
    {
        _layoutMode = mode;
        GetRatioBounds(out Single minR, out Single maxR, out _, out _);
        _splitRatio = Math.Clamp(_splitRatio, minR, maxR);
    }

    public void SetSplitRatio(Single ratio)
    {
        GetRatioBounds(out Single minR, out Single maxR, out _, out _);
        _splitRatio = Math.Clamp(ratio, minR, maxR);
    }

    public void SwapPanes()
    {
        if (!_active) return;
        (_paneAAppId, _paneBAppId) = (_paneBAppId, _paneAAppId);
        (_paneAHost, _paneBHost) = (_paneBHost, _paneAHost);
        _focusedPane = _focusedPane == 0 ? 1 : 0;
    }

    public void SetPaneApp(Int32 paneIdx, String appId)
    {
        if (!_active || String.IsNullOrWhiteSpace(appId)) return;
        String norm = NormalizeSplitAppId(appId, fallback: "notes");
        if (paneIdx == 0 && norm.Equals(_paneBAppId, StringComparison.OrdinalIgnoreCase))
        {
            SwapPanes();
            _pickerTargetPane = -1;
            return;
        }

        if (paneIdx == 1 && norm.Equals(_paneAAppId, StringComparison.OrdinalIgnoreCase))
        {
            SwapPanes();
            _pickerTargetPane = -1;
            return;
        }

        if (paneIdx == 0)
        {
            _paneAHost?.Dispose();
            _paneAAppId = norm;
            _paneAHost = new StandaloneAppHost(_paneAAppId, _rt);
            _focusedPane = 0;
        }
        else
        {
            _paneBHost?.Dispose();
            _paneBAppId = norm;
            _paneBHost = new StandaloneAppHost(_paneBAppId, _rt);
            _focusedPane = 1;
        }

        _pickerTargetPane = -1;
    }

    public void Tick()
    {
        if (!_active) return;
        if (_paneAHost?.NeedsPeriodicTick == true) _paneAHost.Tick();
        if (_paneBHost?.NeedsPeriodicTick == true) _paneBHost.Tick();
    }

    public Boolean ConsumeAsyncDirty()
    {
        if (!_active) return false;
        Boolean d0 = _paneAHost?.ConsumeAsyncDirty() ?? false;
        Boolean d1 = _paneBHost?.ConsumeAsyncDirty() ?? false;
        return d0 || d1;
    }

    public Boolean OnHardwareBack()
    {
        if (!_active) return false;
        if (_pickerTargetPane >= 0)
        {
            _pickerTargetPane = -1;
            return true;
        }

        StandaloneAppHost? focused = _focusedPane == 0 ? _paneAHost : _paneBHost;
        if (focused is not null && focused.OnHardwareBack())
        {
            return true;
        }

        Exit();
        return true;
    }

    public Boolean TryPointerDown(Int32 x, Int32 y)
    {
        if (!_active) return false;
        _activeScrollPane = -1;
        if (_pickerTargetPane >= 0)
        {
            return false;
        }

        // 1. Check live pane viewports first
        if (InRect(x, y, _paneAViewX, _paneAViewY, _paneAViewW, _paneAViewH))
        {
            _focusedPane = 0;
            _activeScrollPane = 0;
            return _paneAHost?.TryBeginPointerDown(x - _paneAViewX, y - _paneAViewY) ?? false;
        }

        if (InRect(x, y, _paneBViewX, _paneBViewY, _paneBViewW, _paneBViewH))
        {
            _focusedPane = 1;
            _activeScrollPane = 1;
            return _paneBHost?.TryBeginPointerDown(x - _paneBViewX, y - _paneBViewY) ?? false;
        }

        // 2. Check central divider grip zone for direct 1:1 resize drag
        if (IsOnDividerGrip(x, y))
        {
            _draggingDivider = true;
            _dividerMoved = false;
            _dragPreviewRatio = _splitRatio;
            _dividerDragStartPos = _layoutMode == SplitLayoutMode.Vertical ? y : x;
            return true;
        }

        // 3. Check pane header drag-to-swap (exclude right-most Expand button)
        Int32 expandReserve = _rt.Fb.Sc(38);
        if (InRect(x, y, _paneAHdrX, _paneAHdrY, Math.Max(20, _paneAHdrW - expandReserve), _paneAHdrH))
        {
            _draggingPane = 0;
            _dragStartX = x;
            _dragStartY = y;
            _dragCurX = x;
            _dragCurY = y;
            _dragMoved = false;
            return true;
        }

        if (InRect(x, y, _paneBHdrX, _paneBHdrY, Math.Max(20, _paneBHdrW - expandReserve), _paneBHdrH))
        {
            _draggingPane = 1;
            _dragStartX = x;
            _dragStartY = y;
            _dragCurX = x;
            _dragCurY = y;
            _dragMoved = false;
            return true;
        }

        return false;
    }

    private Boolean IsOnDividerGrip(Int32 x, Int32 y)
    {
        if (_layoutMode == SplitLayoutMode.Vertical)
        {
            Int32 gripHalfW = _rt.Fb.Sc(58);
            Int32 cx = _divX + (_divW / 2);
            return x >= cx - gripHalfW && x <= cx + gripHalfW &&
                   y >= _divY - _rt.Fb.Sc(6) && y <= _divY + _divH + _rt.Fb.Sc(6);
        }

        Int32 gripHalfH = _rt.Fb.Sc(58);
        Int32 cy = _divY + (_divH / 2);
        return y >= cy - gripHalfH && y <= cy + gripHalfH &&
               x >= _divX - _rt.Fb.Sc(8) && x <= _divX + _divW + _rt.Fb.Sc(8);
    }

    public Boolean TryPointerMove(Int32 x, Int32 y, Int32 dx, Int32 dy, Int32 stepX, Int32 stepY)
    {
        if (!_active) return false;

        if (_draggingDivider)
        {
            Int32 curPos = _layoutMode == SplitLayoutMode.Vertical ? y : x;
            if (Math.Abs(curPos - _dividerDragStartPos) > _rt.Fb.Sc(6))
            {
                _dividerMoved = true;
            }

            if (_dividerMoved)
            {
                Int32 spanStart = _layoutMode == SplitLayoutMode.Vertical ? _availTop : 0;
                Int32 spanLen = Math.Max(100, _layoutMode == SplitLayoutMode.Vertical ? (_availBot - _availTop) : _rt.Fb.Width);
                Single raw = (Single)(curPos - spanStart) / spanLen;
                _dragPreviewRatio = Math.Clamp(raw, 0.10f, 0.90f);
                GetRatioBounds(out Single minR, out Single maxR, out _, out _);
                if (_dragPreviewRatio >= minR && _dragPreviewRatio <= maxR)
                {
                    _splitRatio = _dragPreviewRatio;
                }
            }

            return true;
        }

        if (_draggingPane >= 0)
        {
            _dragCurX = x;
            _dragCurY = y;
            if (Math.Abs(x - _dragStartX) > _rt.Fb.Sc(12) || Math.Abs(y - _dragStartY) > _rt.Fb.Sc(12))
            {
                _dragMoved = true;
            }

            return true;
        }

        if (_pickerTargetPane >= 0)
        {
            if (Math.Abs(dy) > _rt.Fb.Sc(10) && stepY != 0)
            {
                _pickerScrollPx = Math.Clamp(_pickerScrollPx - stepY, 0, _rt.Fb.Sc(540));
                return true;
            }

            return false;
        }

        if (_activeScrollPane == 0 && _paneAHost is not null)
        {
            if (_paneAHost.TryDragMove(x - _paneAViewX, y - _paneAViewY, dx, dy)) return true;
            if (Math.Abs(dy) > _rt.Fb.Sc(12) && Math.Abs(dy) >= Math.Abs(dx) && stepY != 0)
            {
                _paneAHost.OnVerticalScroll(stepY);
                return true;
            }

            if (Math.Abs(dx) > _rt.Fb.Sc(16) && Math.Abs(dx) > Math.Abs(dy) && stepX != 0)
            {
                _paneAHost.OnHorizontalSwipe(stepX);
                return true;
            }
        }
        else if (_activeScrollPane == 1 && _paneBHost is not null)
        {
            if (_paneBHost.TryDragMove(x - _paneBViewX, y - _paneBViewY, dx, dy)) return true;
            if (Math.Abs(dy) > _rt.Fb.Sc(12) && Math.Abs(dy) >= Math.Abs(dx) && stepY != 0)
            {
                _paneBHost.OnVerticalScroll(stepY);
                return true;
            }

            if (Math.Abs(dx) > _rt.Fb.Sc(16) && Math.Abs(dx) > Math.Abs(dy) && stepX != 0)
            {
                _paneBHost.OnHorizontalSwipe(stepX);
                return true;
            }
        }

        return false;
    }

    public Boolean TryPointerUp(Int32 x, Int32 y)
    {
        if (!_active) return false;

        if (_draggingDivider)
        {
            Boolean moved = _dividerMoved;
            Single finalRatio = _dragPreviewRatio;
            _draggingDivider = false;
            _dividerMoved = false;

            if (!moved)
            {
                // Quick tap on center grip snaps cleanly back to balanced 50/50!
                _splitRatio = 0.5f;
                return true;
            }

            // Dragging past <16% or >84% promotes the surviving app straight to full screen!
            if (finalRatio < 0.16f)
            {
                String survivor = _paneBAppId;
                Exit();
                _rt.RequestLaunchApp(survivor);
                return true;
            }

            if (finalRatio > 0.84f)
            {
                String survivor = _paneAAppId;
                Exit();
                _rt.RequestLaunchApp(survivor);
                return true;
            }

            // Gentle magnetic snap detents (33/50/67% vertical & landscape, 40/50/60% portrait horizontal)
            GetRatioBounds(out Single minR, out Single maxR, out Single lowSnap, out Single highSnap);
            if (MathF.Abs(finalRatio - 0.50f) < 0.045f) _splitRatio = 0.50f;
            else if (MathF.Abs(finalRatio - lowSnap) < 0.035f) _splitRatio = lowSnap;
            else if (MathF.Abs(finalRatio - highSnap) < 0.035f) _splitRatio = highSnap;
            else _splitRatio = Math.Clamp(finalRatio, minR, maxR);
            return true;
        }

        if (_draggingPane >= 0)
        {
            Int32 pane = _draggingPane;
            Boolean moved = _dragMoved;
            _draggingPane = -1;
            _dragMoved = false;
            if (moved)
            {
                Int32 pos = _layoutMode == SplitLayoutMode.Vertical ? y : x;
                Boolean droppedInOtherHalf = (pane == 0 && pos > _divCenterAxis) || (pane == 1 && pos < _divCenterAxis);
                if (droppedInOtherHalf)
                {
                    SwapPanes();
                }

                return true;
            }

            // Clean tap on pane title opens the App Picker for that pane!
            _focusedPane = pane;
            _pickerTargetPane = pane;
            _pickerScrollPx = 0;
            return true;
        }

        if (_activeScrollPane == 0 && _paneAHost is not null && _paneAHost.TryDragEnd(x - _paneAViewX, y - _paneAViewY))
        {
            _activeScrollPane = -1;
            return true;
        }

        if (_activeScrollPane == 1 && _paneBHost is not null && _paneBHost.TryDragEnd(x - _paneBViewX, y - _paneBViewY))
        {
            _activeScrollPane = -1;
            return true;
        }

        _activeScrollPane = -1;
        return false;
    }

    public Boolean HandleTapInPane(Int32 x, Int32 y)
    {
        if (!_active || _pickerTargetPane >= 0) return false;

        if (InRect(x, y, _paneAViewX, _paneAViewY, _paneAViewW, _paneAViewH) && _paneAHost is not null)
        {
            _focusedPane = 0;
            Int32 lx = x - _paneAViewX;
            Int32 ly = y - _paneAViewY;
            for (Int32 i = _paneAHits.Count - 1; i >= 0; i--)
            {
                HitBox hb = _paneAHits[i];
                if (lx >= hb.X && lx <= hb.X + hb.W && ly >= hb.Y && ly <= hb.Y + hb.H)
                {
                    if (hb.Action is LiteAction.KeyToggleShift or LiteAction.KeyToggleSymbols or LiteAction.KeyToggleAccents)
                    {
                        _rt.HandleKeyboardLayerToggle(hb.Action);
                    }
                    else
                    {
                        _paneAHost.HandleAction(hb, lx, ly);
                    }

                    return true;
                }
            }

            return true;
        }

        if (InRect(x, y, _paneBViewX, _paneBViewY, _paneBViewW, _paneBViewH) && _paneBHost is not null)
        {
            _focusedPane = 1;
            Int32 lx = x - _paneBViewX;
            Int32 ly = y - _paneBViewY;
            for (Int32 i = _paneBHits.Count - 1; i >= 0; i--)
            {
                HitBox hb = _paneBHits[i];
                if (lx >= hb.X && lx <= hb.X + hb.W && ly >= hb.Y && ly <= hb.Y + hb.H)
                {
                    if (hb.Action is LiteAction.KeyToggleShift or LiteAction.KeyToggleSymbols or LiteAction.KeyToggleAccents)
                    {
                        _rt.HandleKeyboardLayerToggle(hb.Action);
                    }
                    else
                    {
                        _paneBHost.HandleAction(hb, lx, ly);
                    }

                    return true;
                }
            }

            return true;
        }

        return false;
    }

    public Boolean HandleShellSplitAction(HitBox hit)
    {
        switch (hit.Action)
        {
            case LiteAction.SplitSwap:
                SwapPanes();
                return true;
            case LiteAction.SplitToggleLayout:
                ToggleLayoutMode();
                return true;
            case LiteAction.SplitResetRatio:
                _splitRatio = 0.5f;
                return true;
            case LiteAction.SplitExit:
                Exit();
                return true;
            case LiteAction.SplitOpenPicker:
                _pickerTargetPane = Math.Clamp(hit.Param, 0, 1);
                _pickerScrollPx = 0;
                return true;
            case LiteAction.SplitClosePicker:
                _pickerTargetPane = -1;
                return true;
            case LiteAction.SplitPickApp:
                if (_pickerTargetPane >= 0 && !String.IsNullOrEmpty(hit.StrParam))
                {
                    SetPaneApp(_pickerTargetPane, hit.StrParam);
                }

                return true;
            default:
                return false;
        }
    }

    public Boolean HandleKeyAction(HitBox kbHit)
    {
        if (!_active || _pickerTargetPane >= 0) return false;
        StandaloneAppHost? target = _focusedPane == 0 ? _paneAHost : _paneBHost;
        return target is not null && target.HandleAction(kbHit, 0, 0);
    }

    public void Render(
        FramebufferCanvas fb,
        List<HitBox> hits,
        LiteTheme th,
        Int32 barH,
        Int32 navH,
        IReadOnlyList<InstalledAppDescriptor> apps)
    {
        fb.FillRect(0, 0, fb.Width, fb.Height, th.Bg);

        _availTop = barH;
        _availBot = fb.Height - navH;
        Int32 availH = Math.Max(fb.Sc(240), _availBot - _availTop);
        _hdrH = fb.Sc(30);
        _divThick = fb.Sc(30);

        if (_layoutMode == SplitLayoutMode.Vertical)
        {
            Int32 panesTotalH = Math.Max(fb.Sc(140), availH - (_hdrH * 2) - _divThick);
            Int32 viewAH = Math.Clamp((Int32)MathF.Round(panesTotalH * _splitRatio), fb.Sc(72), panesTotalH - fb.Sc(72));
            Int32 viewBH = panesTotalH - viewAH;

            _paneAHdrX = 0; _paneAHdrY = _availTop; _paneAHdrW = fb.Width; _paneAHdrH = _hdrH;
            _paneAViewX = 0; _paneAViewY = _paneAHdrY + _hdrH; _paneAViewW = fb.Width; _paneAViewH = viewAH;

            _divX = 0; _divY = _paneAViewY + _paneAViewH; _divW = fb.Width; _divH = _divThick;
            _divCenterAxis = _divY + (_divH / 2);

            _paneBHdrX = 0; _paneBHdrY = _divY + _divH; _paneBHdrW = fb.Width; _paneBHdrH = _hdrH;
            _paneBViewX = 0; _paneBViewY = _paneBHdrY + _hdrH; _paneBViewW = fb.Width; _paneBViewH = viewBH;
        }
        else
        {
            Int32 panesTotalW = Math.Max(fb.Sc(180), fb.Width - _divThick);
            Int32 paneAW = Math.Clamp((Int32)MathF.Round(panesTotalW * _splitRatio), fb.Sc(96), panesTotalW - fb.Sc(96));
            Int32 paneBW = panesTotalW - paneAW;
            Int32 viewH = Math.Max(fb.Sc(120), availH - _hdrH);

            _paneAHdrX = 0; _paneAHdrY = _availTop; _paneAHdrW = paneAW; _paneAHdrH = _hdrH;
            _paneAViewX = 0; _paneAViewY = _availTop + _hdrH; _paneAViewW = paneAW; _paneAViewH = viewH;

            _divX = paneAW; _divY = _availTop; _divW = _divThick; _divH = availH;
            _divCenterAxis = _divX + (_divW / 2);

            _paneBHdrX = _divX + _divW; _paneBHdrY = _availTop; _paneBHdrW = paneBW; _paneBHdrH = _hdrH;
            _paneBViewX = _paneBHdrX; _paneBViewY = _availTop + _hdrH; _paneBViewW = paneBW; _paneBViewH = viewH;
        }

        // 1. Render Pane A (Top or Left)
        DrawPaneHeader(fb, hits, th, 0, _paneAAppId, _paneAHdrX, _paneAHdrY, _paneAHdrW, _paneAHdrH, focused: _focusedPane == 0);
        _paneAFb.ConfigureSubViewport(fb, _paneAViewW, _paneAViewH);
        _paneAHits.Clear();
        _paneAHost?.Render(_paneAFb, _paneAHits, th, overrideBarH: 0, overrideNavH: 0);
        fb.BlitCanvasOpaque(_paneAFb, _paneAViewX, _paneAViewY);

        // 2. Render Pane B (Bottom or Right)
        DrawPaneHeader(fb, hits, th, 1, _paneBAppId, _paneBHdrX, _paneBHdrY, _paneBHdrW, _paneBHdrH, focused: _focusedPane == 1);
        _paneBFb.ConfigureSubViewport(fb, _paneBViewW, _paneBViewH);
        _paneBHits.Clear();
        _paneBHost?.Render(_paneBFb, _paneBHits, th, overrideBarH: 0, overrideNavH: 0);
        fb.BlitCanvasOpaque(_paneBFb, _paneBViewX, _paneBViewY);

        // 3. Render LUMUI Theme-Native Interactive Divider Bar
        DrawLumuiSplitDivider(fb, hits, th);

        // 4. Live Resize Ratio HUD / Expand-to-Full-Screen Preview while dragging Divider
        if (_draggingDivider && _dividerMoved)
        {
            String hud;
            Boolean willExpand = _dragPreviewRatio < 0.16f || _dragPreviewRatio > 0.84f;
            if (_dragPreviewRatio < 0.16f)
            {
                hud = $"Release to expand {ResolveNiceAppName(_paneBAppId, apps)}";
            }
            else if (_dragPreviewRatio > 0.84f)
            {
                hud = $"Release to expand {ResolveNiceAppName(_paneAAppId, apps)}";
            }
            else
            {
                Int32 pA = (Int32)MathF.Round(_splitRatio * 100);
                hud = $"{pA}%  ·  {100 - pA}%";
            }

            Int32 pw = Math.Min(fb.Width - fb.Sc(32), fb.MeasureText(hud, fb.Sc(12.5f), 1) + fb.Sc(30));
            Int32 ph = fb.Sc(34);
            Int32 px = (fb.Width - pw) / 2;
            Int32 py = _layoutMode == SplitLayoutMode.Vertical
                ? Math.Clamp(_divY - ph - fb.Sc(8), _availTop + fb.Sc(6), _availBot - ph - fb.Sc(6))
                : _availTop + ((availH - ph) / 2);
            fb.FillRect(px, py, pw, ph, willExpand ? th.Accent : th.Surface);
            fb.StrokeRect(px, py, pw, ph, fb.Sc(1.5f), willExpand ? FramebufferCanvas.Hex(0xFFFFFF) : th.Accent);
            Int32 tw = fb.MeasureText(hud, fb.Sc(12.5f), 1);
            fb.DrawText(px + ((pw - tw) / 2), py + fb.Sc(22), hud, fb.Sc(12.5f), 1, willExpand ? FramebufferCanvas.Hex(0xFFFFFF) : th.Ink, pw - fb.Sc(12));
        }

        // 5. Live Drag-Header-to-Swap Drop Target Highlight + Editorial Floating Pill
        if (_draggingPane >= 0 && _dragMoved)
        {
            Int32 pos = _layoutMode == SplitLayoutMode.Vertical ? _dragCurY : _dragCurX;
            Boolean overOther = (_draggingPane == 0 && pos > _divCenterAxis) || (_draggingPane == 1 && pos < _divCenterAxis);
            if (overOther)
            {
                Int32 tx = _draggingPane == 0 ? _paneBHdrX : _paneAHdrX;
                Int32 ty = _draggingPane == 0 ? _paneBHdrY : _paneAHdrY;
                Int32 tw = _draggingPane == 0 ? _paneBHdrW : _paneAHdrW;
                Int32 th2 = _draggingPane == 0 ? (_paneBHdrH + _paneBViewH) : (_paneAHdrH + _paneAViewH);
                fb.FillRect(tx, ty, tw, th2, FramebufferCanvas.Rgba((Byte)((th.Accent >> 16) & 0xFF), (Byte)((th.Accent >> 8) & 0xFF), (Byte)(th.Accent & 0xFF), 48));
                fb.StrokeRect(tx + fb.Sc(2), ty + fb.Sc(2), tw - fb.Sc(4), th2 - fb.Sc(4), fb.Sc(2.5f), th.Accent);
            }

            String draggedName = ResolveNiceAppName(_draggingPane == 0 ? _paneAAppId : _paneBAppId, apps);
            String hint = overOther ? $"Drop to swap {draggedName}" : $"Drag {draggedName} across divider";
            Int32 pillW = Math.Min(fb.Width - fb.Sc(32), fb.MeasureText(hint, fb.Sc(12.5f), 1) + fb.Sc(32));
            Int32 pillH = fb.Sc(38);
            Int32 px = Math.Clamp(_dragCurX - (pillW / 2), fb.Sc(8), fb.Width - pillW - fb.Sc(8));
            Int32 py = Math.Clamp(_dragCurY - (pillH / 2), _availTop + fb.Sc(6), _availBot - pillH - fb.Sc(6));
            fb.FillRect(px, py, pillW, pillH, overOther ? th.Accent : th.Surface);
            fb.StrokeRect(px, py, pillW, pillH, fb.Sc(1.5f), overOther ? FramebufferCanvas.Hex(0xFFFFFF) : th.Accent);
            fb.DrawText(px + fb.Sc(16), py + fb.Sc(24), hint, fb.Sc(12.5f), 1, overOther ? FramebufferCanvas.Hex(0xFFFFFF) : th.Ink, pillW - fb.Sc(24));
        }

        // 6. LUMUI-Native App Picker Modal Sheet
        if (_pickerTargetPane >= 0)
        {
            RenderAppPickerOverlay(fb, hits, th, barH, _availBot, apps);
        }
    }

    private void DrawPaneHeader(FramebufferCanvas fb, List<HitBox> hits, LiteTheme th, Int32 paneIdx, String appId, Int32 x, Int32 y, Int32 w, Int32 h, Boolean focused)
    {
        fb.FillRect(x, y, w, h, focused ? th.Surface : th.Bg);
        fb.FillRect(x, y + h - 1, w, 1, th.Hairline);

        // Crisp 3dp LUMUI accent edge on active pane
        if (focused)
        {
            fb.FillRect(x, y, w, Math.Max(2, fb.Sc(2.5f)), th.Accent);
        }

        Int32 cy = y + (h / 2) + (focused ? 1 : 0);
        UInt32 brand = LiteUiPrimitives.BrandColorForApp(appId, th.Accent);
        fb.DrawGlyphCentered(x + fb.Sc(16), cy, LiteUiPrimitives.IconForApp(appId), fb.Sc(11.5f), 3, focused ? brand : th.Ink2);

        String name = CapitalizeAppId(appId);
        Int32 expandW = fb.Sc(34);
        Int32 nameMaxW = Math.Max(fb.Sc(40), w - expandW - fb.Sc(46));
        Int32 nameW = fb.DrawText(x + fb.Sc(30), y + fb.Sc(20), name, fb.Sc(12.5f), focused ? 1 : 0, focused ? th.Ink : th.Ink2, nameMaxW);
        fb.DrawGlyphCentered(x + fb.Sc(30) + Math.Min(nameW, nameMaxW) + fb.Sc(10), cy, LumuiDesignTokens.Glyphs.ChevronDown, fb.Sc(8.5f), 3, th.Ink2);

        // Tap title opens App Picker; right icon expands this pane to full screen
        LiteUiPrimitives.DrawIconButton(
            fb, hits, x + w - expandW - fb.Sc(2), y, expandW, h, 0, 0,
            focused ? th.Ink : th.Ink2, LumuiDesignTokens.Glyphs.Expand, fb.Sc(11.5f), 3,
            LiteAction.SplitExpandPane, paneIdx, appId);
    }

    private void DrawLumuiSplitDivider(FramebufferCanvas fb, List<HitBox> hits, LiteTheme th)
    {
        fb.FillRect(_divX, _divY, _divW, _divH, th.Surface2);

        if (_layoutMode == SplitLayoutMode.Vertical)
        {
            fb.FillRect(_divX, _divY, _divW, 1, th.Hairline);
            fb.FillRect(_divX, _divY + _divH - 1, _divW, 1, th.Hairline);

            Int32 cy = _divY + (_divH / 2);
            Int32 btnW = fb.Sc(44);

            // Left: Cycle Layout (Vertical <-> Horizontal) with crisp custom vector split icon
            DrawSplitModeIcon(fb, _divX + fb.Sc(22), cy, showHorizontalTarget: true, th.Ink);
            LiteUiPrimitives.AddHit(fb, hits, _divX, _divY, btnW, _divH, LiteAction.SplitToggleLayout);

            // Second-left: Swap Panes
            LiteUiPrimitives.DrawIconButton(fb, hits, _divX + btnW, _divY, btnW, _divH, 0, 0, th.Ink, LumuiDesignTokens.Glyphs.ArrowsUpDown, fb.Sc(12.5f), 3, LiteAction.SplitSwap);

            // Center: Draggable LUMUI Resize Pill Handle
            Int32 pillW = fb.Sc(44);
            Int32 pillH = Math.Max(3, fb.Sc(3.5f));
            fb.FillRect(_divX + ((_divW - pillW) / 2), cy - (pillH / 2), pillW, pillH, _draggingDivider ? th.Accent : th.Ink2);

            // Right: Close Split Screen (strictly monochrome per LUMUI contract)
            LiteUiPrimitives.DrawIconButton(fb, hits, _divX + _divW - btnW, _divY, btnW, _divH, 0, 0, th.Ink, LumuiDesignTokens.Glyphs.Close, fb.Sc(13), 3, LiteAction.SplitExit);
        }
        else
        {
            fb.FillRect(_divX, _divY, 1, _divH, th.Hairline);
            fb.FillRect(_divX + _divW - 1, _divY, 1, _divH, th.Hairline);

            Int32 cx = _divX + (_divW / 2);
            Int32 btnH = fb.Sc(44);

            // Top: Cycle Layout (Horizontal -> Vertical) with crisp custom vector split icon
            DrawSplitModeIcon(fb, cx, _divY + fb.Sc(24), showHorizontalTarget: false, th.Ink);
            LiteUiPrimitives.AddHit(fb, hits, _divX, _divY, _divW, btnH, LiteAction.SplitToggleLayout);

            // Second-top: Swap Left <-> Right
            LiteUiPrimitives.DrawIconButton(fb, hits, _divX, _divY + btnH, _divW, btnH, 0, 0, th.Ink, LumuiDesignTokens.Glyphs.ArrowsLeftRight, fb.Sc(12), 3, LiteAction.SplitSwap);

            // Center: Vertical Draggable LUMUI Resize Pill Handle
            Int32 pillW = Math.Max(3, fb.Sc(3.5f));
            Int32 pillH = fb.Sc(44);
            fb.FillRect(cx - (pillW / 2), _divY + ((_divH - pillH) / 2), pillW, pillH, _draggingDivider ? th.Accent : th.Ink2);

            // Bottom: Close Split Screen
            LiteUiPrimitives.DrawIconButton(fb, hits, _divX, _divY + _divH - btnH, _divW, btnH, 0, 0, th.Ink, LumuiDesignTokens.Glyphs.Close, fb.Sc(13), 3, LiteAction.SplitExit);
        }
    }

    /// <summary>
    /// Draws a crisp pixel-sharp LUMUI vector icon depicting side-by-side vs stacked split layout.
    /// </summary>
    private static void DrawSplitModeIcon(FramebufferCanvas fb, Int32 cx, Int32 cy, Boolean showHorizontalTarget, UInt32 col)
    {
        Int32 sz = fb.Sc(15);
        Int32 x = cx - (sz / 2);
        Int32 y = cy - (sz / 2);
        Int32 stroke = Math.Max(1, fb.Sc(1.4f));
        fb.StrokeRect(x, y, sz, sz, stroke, col);
        if (showHorizontalTarget)
        {
            fb.FillRect(cx - 1, y, Math.Max(2, fb.Sc(1.4f)), sz, col);
        }
        else
        {
            fb.FillRect(x, cy - 1, sz, Math.Max(2, fb.Sc(1.4f)), col);
        }
    }

    private void RenderAppPickerOverlay(
        FramebufferCanvas fb,
        List<HitBox> hits,
        LiteTheme th,
        Int32 barH,
        Int32 availBot,
        IReadOnlyList<InstalledAppDescriptor> apps)
    {
        hits.Clear();
        fb.FillRect(0, barH, fb.Width, availBot - barH, FramebufferCanvas.Rgba(8, 10, 16, 165));
        LiteUiPrimitives.AddHit(fb, hits, 0, barH, fb.Width, availBot - barH, LiteAction.SplitClosePicker);

        Int32 pad = LumuiChrome.PagePad(fb);
        Int32 sheetTop = barH + fb.Sc(40);
        Int32 sheetBot = availBot - fb.Sc(14);
        Int32 sheetW = fb.Width - (pad * 2);
        Int32 sheetH = sheetBot - sheetTop;
        fb.FillRect(pad, sheetTop, sheetW, sheetH, th.Bg);
        fb.FillRect(pad, sheetTop, sheetW, fb.Sc(3), th.Accent);

        String slotLabel = _layoutMode == SplitLayoutMode.Vertical
            ? (_pickerTargetPane == 0 ? "Choose top app" : "Choose bottom app")
            : (_pickerTargetPane == 0 ? "Choose left app" : "Choose right app");
        fb.DrawText(pad + fb.Sc(16), sheetTop + fb.Sc(24), "SPLIT SCREEN", fb.Sc(10), 1, th.InkAccent, sheetW - fb.Sc(64));
        fb.DrawText(pad + fb.Sc(16), sheetTop + fb.Sc(50), slotLabel, fb.Sc(22), 2, th.Ink, sheetW - fb.Sc(64));
        LiteUiPrimitives.DrawCircleAction(fb, hits, pad + sheetW - fb.Sc(28), sheetTop + fb.Sc(32), fb.Sc(15), th.Ink2, th.Ink, LumuiDesignTokens.Glyphs.Close, fb.Sc(12), LiteAction.SplitClosePicker);
        fb.FillRect(pad + fb.Sc(14), sheetTop + fb.Sc(62), sheetW - fb.Sc(28), 1, th.Hairline);

        Int32 gridTop = sheetTop + fb.Sc(72);
        Int32 gridBot = sheetBot - fb.Sc(12);
        fb.SetClip(pad, gridTop, pad + sheetW, gridBot);

        Int32 cols = fb.IsLandscape ? 4 : 3;
        Int32 gap = fb.Sc(8);
        Int32 innerPad = fb.Sc(14);
        Int32 cw = (sheetW - (innerPad * 2) - (gap * (cols - 1))) / cols;
        Int32 ch = fb.Sc(76);

        List<InstalledAppDescriptor> pickable = [];
        for (Int32 i = 0; i < apps.Count; i++)
        {
            if (apps[i].Id.Equals("camera", StringComparison.OrdinalIgnoreCase)) continue;
            pickable.Add(apps[i]);
        }

        if (pickable.Count == 0)
        {
            String[] defaults = ["browser", "battery", "maps", "notes", "calculator", "weather", "tasks", "clock", "settings", "music", "photos", "files"];
            for (Int32 i = 0; i < defaults.Length; i++)
            {
                pickable.Add(new InstalledAppDescriptor(defaults[i], CapitalizeAppId(defaults[i]), String.Empty, String.Empty, false));
            }
        }

        for (Int32 i = 0; i < pickable.Count; i++)
        {
            InstalledAppDescriptor app = pickable[i];
            Int32 col = i % cols;
            Int32 row = i / cols;
            Int32 cx = pad + innerPad + (col * (cw + gap));
            Int32 cy = gridTop + (row * (ch + gap)) - _pickerScrollPx;
            if (cy + ch < gridTop || cy > gridBot) continue;

            Boolean isCurrent = (_pickerTargetPane == 0 && app.Id.Equals(_paneAAppId, StringComparison.OrdinalIgnoreCase)) ||
                                (_pickerTargetPane == 1 && app.Id.Equals(_paneBAppId, StringComparison.OrdinalIgnoreCase));
            UInt32 brand = LiteUiPrimitives.BrandColorForApp(app.Id, th.Accent);
            fb.FillRect(cx, cy, cw, ch, isCurrent ? brand : th.Surface);
            fb.StrokeRect(cx, cy, cw, ch, isCurrent ? fb.Sc(2.0f) : Math.Max(1, fb.Sc(1.0f)), isCurrent ? th.Accent : th.Hairline);
            if (!isCurrent) fb.FillRect(cx, cy, cw, fb.Sc(3), brand);
            fb.DrawGlyphCentered(cx + (cw / 2), cy + fb.Sc(30), LiteUiPrimitives.IconForApp(app.Id), fb.Sc(18), 3, isCurrent ? FramebufferCanvas.Hex(0xFFFFFF) : brand);
            Int32 nw = fb.MeasureText(app.Name, fb.Sc(11.5f), 1);
            fb.DrawText(cx + Math.Max(fb.Sc(4), (cw - nw) / 2), cy + ch - fb.Sc(12), app.Name, fb.Sc(11.5f), 1, isCurrent ? FramebufferCanvas.Hex(0xFFFFFF) : th.Ink, cw - fb.Sc(8));

            Int32 ht = Math.Max(gridTop, cy);
            Int32 hb = Math.Min(gridBot, cy + ch);
            if (hb > ht)
            {
                LiteUiPrimitives.AddHit(fb, hits, cx, ht, cw, hb - ht, LiteAction.SplitPickApp, i, app.Id);
            }
        }

        Int32 totalRows = Math.Max(1, (pickable.Count + cols - 1) / cols);
        Int32 contentH = (totalRows * (ch + gap)) + fb.Sc(12);
        LumuiChrome.DrawScrollbar(fb, th, gridTop, gridBot, contentH, _pickerScrollPx);
        fb.ResetClip();
    }

    private static Boolean InRect(Int32 x, Int32 y, Int32 rx, Int32 ry, Int32 rw, Int32 rh) =>
        x >= rx && x < rx + rw && y >= ry && y < ry + rh;

    private static String NormalizeSplitAppId(String? raw, String fallback)
    {
        if (String.IsNullOrWhiteSpace(raw)) return fallback;
        String clean = raw.Trim().ToLowerInvariant();
        Int32 colon = clean.IndexOf(':');
        if (colon > 0) clean = clean[..colon];
        if (clean == "camera") return fallback;
        return clean;
    }

    private static String ResolveNiceAppName(String appId, IReadOnlyList<InstalledAppDescriptor> apps)
    {
        for (Int32 i = 0; i < apps.Count; i++)
        {
            if (apps[i].Id.Equals(appId, StringComparison.OrdinalIgnoreCase)) return apps[i].Name;
        }

        return CapitalizeAppId(appId);
    }

    private static String CapitalizeAppId(String id)
    {
        if (String.IsNullOrEmpty(id)) return "App";
        return id.ToLowerInvariant() switch
        {
            "radio" => "FM Radio",
            _ => Char.ToUpperInvariant(id[0]) + id[1..]
        };
    }

    private void DisposeHosts()
    {
        _paneAHost?.Dispose();
        _paneBHost?.Dispose();
        _paneAHost = null;
        _paneBHost = null;
    }

    public void Dispose()
    {
        DisposeHosts();
        _paneAFb.Dispose();
        _paneBFb.Dispose();
    }
}
