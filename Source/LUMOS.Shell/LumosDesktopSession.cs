using System.Globalization;
using LUMOS.Core;
using LUMOS.Sdk;
using LUMOS.UI;

namespace LUMOS.Shell;

internal enum DesktopViewMode : Byte
{
    Start = 0,
    AllApps = 1,
    SingleApp = 2,
    SplitMultitask = 3
}

/// <summary>
/// Hardware-agnostic LUMOS Desktop session driven by any <see cref="ILumosDisplayOutput"/>
/// (USB stream, DisplayLink dock, MHL/HDMI, or USB-C DP).
/// Features a full-bleed Mosaic Start screen with no taskbar, an always-visible top status bar
/// that expands into Action Center on top-edge hover/click, a bottom-edge expander revealing the
/// Open Apps switcher, full keyboard and mouse support for LUMOS apps, and 2-app side-by-side
/// multitasking triggered by holding the Super key or the phone's center Home button.
/// </summary>
internal sealed class LumosDesktopSession : IDisposable
{
    private sealed class DesktopAppInstance : IDisposable
    {
        public readonly String AppId;
        public readonly StandaloneAppHost Host;
        public readonly FramebufferCanvas Canvas = new() { SuppressSoftKeyboard = true };
        public readonly List<HitBox> Hits = [];
        public UInt32[]? Thumbnail;
        public Int32 ThumbW;
        public Int32 ThumbH;
        public Int64 LastUsedMs;

        public DesktopAppInstance(String appId, LiteShellRuntime rt)
        {
            AppId = appId;
            Host = new StandaloneAppHost(appId, rt);
            LastUsedMs = Environment.TickCount64;
        }

        public void CaptureThumbnail(Int32 targetW, Int32 targetH)
        {
            if (Canvas.Width <= 0 || Canvas.Height <= 0 || targetW <= 0 || targetH <= 0) return;
            ReadOnlySpan<UInt32> src = Canvas.BackbufferSpan;
            if (src.Length < Canvas.Width * Canvas.Height) return;
            if (Thumbnail is null || ThumbW != targetW || ThumbH != targetH)
            {
                Thumbnail = new UInt32[targetW * targetH];
                ThumbW = targetW;
                ThumbH = targetH;
            }

            Int32 sw = Canvas.Width;
            Int32 sh = Canvas.Height;
            for (Int32 y = 0; y < targetH; y++)
            {
                Int32 sy = (Int32)(((Int64)y * sh) / targetH);
                Int32 sRow = sy * sw;
                Int32 dRow = y * targetW;
                for (Int32 x = 0; x < targetW; x++)
                {
                    Int32 sx = (Int32)(((Int64)x * sw) / targetW);
                    Thumbnail[dRow + x] = src[sRow + sx];
                }
            }
        }

        public void Dispose()
        {
            Host.Dispose();
            Canvas.Dispose();
        }
    }

    private readonly record struct DesktopTileCard(
        String AppId,
        String GroupLabel,
        Int32 X,
        Int32 Y,
        Int32 W,
        Int32 H,
        StartTileSize Size,
        Boolean IsPinned);

    private readonly record struct DesktopHit(
        Int32 X,
        Int32 Y,
        Int32 W,
        Int32 H,
        String Action,
        String? Arg = null,
        Int32 Param = 0);

    private readonly LiteShellRuntime _rt;
    private readonly LumosLinuxFbDisplayOutput _fbOutput;
    private readonly LumosUsbDisplayServerOutput _usbOutput;
    private readonly FramebufferCanvas _fb = new();
    private readonly LumosDisplayListWriter _dlWriter = new();
    private readonly List<DesktopAppInstance> _openApps = [];
    private readonly List<DesktopTileCard> _startCards = [];
    private readonly List<DesktopHit> _hits = [];

    private DesktopViewMode _mode = DesktopViewMode.Start;
    private DesktopViewMode _modeBeforeStart = DesktopViewMode.Start;
    private String? _activeAppId;

    // Side-by-side 2-app Multitask state
    private String _splitLeftAppId = "browser";
    private String _splitRightAppId = "notes";
    private Single _splitRatio = 0.5f;
    private Int32 _splitFocusedPane; // 0=Left, 1=Right
    private Int32 _splitPickerPane = -1;
    private Int32 _splitPickerScrollPx;
    private Boolean _draggingSplitDivider;
    private Single _splitDragPreviewRatio = 0.5f;
    private Int32 _splitDivX, _splitDivY, _splitDivW, _splitDivH;
    private Int32 _splitLeftViewX, _splitLeftViewY, _splitLeftViewW, _splitLeftViewH;
    private Int32 _splitRightViewX, _splitRightViewY, _splitRightViewW, _splitRightViewH;

    // Hot-edge expanders (Top = Status Bar -> Action Center; Bottom = Open Apps Switcher)
    private Boolean _topDrawerOpen;
    private Single _topDrawerAnim;
    private Int32 _topDrawerLeftScrollY;
    private Int32 _topDrawerLeftMaxScrollY;
    private Int32 _topDrawerRightScrollY;
    private Int32 _topDrawerRightMaxScrollY;
    private Int32 _topDrawerSplitX;
    private Int32 _topDrawerBottomY;
    private Boolean _bottomHintVisible;
    private Boolean _bottomDrawerOpen;
    private Single _bottomDrawerAnim;
    private Int64 _bottomEdgeHoverStartMs;
    private Int64 _topEdgeHoverStartMs;
    private Int32 _bottomDrawerScrollX;
    private Int32 _bottomDrawerMaxScrollX;
    private Int32 _bottomDrawerTopY;
    private Boolean _draggingVolSlider;
    private Boolean _draggingBrtSlider;
    private Int32 _volSliderX, _volSliderW;
    private Int32 _brtSliderX, _brtSliderW;

    // Desktop Lock Screen & PIN state (shares LumosPasscodeStore & LumosPinAttemptTracker!)
    private Boolean _desktopPinPromptOpen;
    private String _desktopPinBuffer = String.Empty;
    private String _desktopPinError = String.Empty;

    // Start & All Apps scrolling, search, and right-click context menus
    private Int32 _startScrollX;
    private Single _startScrollTargetX;
    private Single _startScrollSmoothX;
    private Int32 _startMaxScrollX;
    private Int32 _allAppsScrollY;
    private Int32 _allAppsMaxScrollY;
    private String _startSearchQuery = String.Empty;
    private String? _contextMenuAppId;
    private Boolean _contextMenuIsPinned;
    private Int32 _contextMenuX;
    private Int32 _contextMenuY;
    private IReadOnlyList<LumosContextMenuItem>? _appContextItems;
    private DesktopAppInstance? _appContextTarget;
    private Int32 _appContextLocalX;
    private Int32 _appContextLocalY;
    private Int32 _appContextX;
    private Int32 _appContextY;

    // Start Edit Mode (Right-click = Phone long-press!) & Drag-and-Drop tile rearranging
    private Boolean _startEditMode;
    private String? _dragTileAppId;
    private String? _dragTileHoverAppId;
    private Boolean _dragTileActive;
    private Int32 _dragTileW, _dragTileH, _dragTileOffX, _dragTileOffY;

    // Keyboard Tab navigation & Screen Reader accessibility focus ring
    private readonly record struct FocusTarget(Int32 X, Int32 Y, Int32 W, Int32 H, String Label, String Role, String Action, String? Arg = null);
    private readonly List<FocusTarget> _focusTargets = [];
    private Int32 _tabFocusIdx = -1;
    private Boolean _tabFocusActive;

    // Hosted app slider bounds (desktop screen coordinates, e.g. Settings Sound/Display sliders)
    private Int32 _appVolX, _appVolY, _appVolW, _appVolH;
    private Int32 _appBrtX, _appBrtY, _appBrtW, _appBrtH;

    // Desktop toast overlay
    private String _desktopToastText = String.Empty;
    private Int64 _desktopToastExpireMs;

    // Pointer, hover coalescing & Super-key hold state
    private Int32 _mouseX = -100;
    private Int32 _mouseY = -100;
    private Int32 _lastHoverSig = Int32.MinValue;
    private Boolean _mouseLeftDown;
    private Int32 _downX;
    private Int32 _downY;
    private Int32 _lastDragX;
    private Int32 _lastDragY;
    private Boolean _mouseDragged;
    private Int32 _activeDragPane = -1; // -1=none, 0=single/left, 1=right
    private Int64 _superDownMs;
    private Boolean _superLongHandled;

    // Frame timing & dirty tracking
    private Boolean _dirty = true;
    private Int64 _lastFrameMs;
    private Int64 _lastAnimTickMs;
    private Int64 _lastPeriodicMs;
    private Int32 _lastPeriodicVisualHash;
    private UInt32[] _auraStartLayerCache = [];
    private Int32 _auraStartLayerW;
    private Int32 _auraStartLayerH;
    private Int32 _auraStartLayerKey;
    private readonly List<DesktopHit> _auraStartCachedHits = [];
    private Boolean _lastReportedLocked;
    private Byte _lastReportedMode = 255;
    private Int32 _lastReportedOpenCount = -1;
    private Boolean _wasConnected;

    public Boolean IsActive => ActiveOutput is not null;
    public Boolean IsBusyOrAnimating =>
        _dirty ||
        _mouseLeftDown ||
        _draggingSplitDivider ||
        _draggingVolSlider ||
        _draggingBrtSlider ||
        MathF.Abs(_startScrollTargetX - _startScrollSmoothX) > 0.6f ||
        (_topDrawerAnim > 0.001f && _topDrawerAnim < 0.999f) ||
        (_bottomDrawerAnim > 0.001f && _bottomDrawerAnim < 0.999f) ||
        _superDownMs > 0 ||
        _bottomEdgeHoverStartMs > 0 ||
        _topEdgeHoverStartMs > 0;

    private ILumosDisplayOutput? ActiveOutput =>
        _fbOutput.IsConnected ? _fbOutput : (_usbOutput.IsConnected ? _usbOutput : null);

    public LumosDesktopSession(LiteShellRuntime rt, Boolean lowRamMode)
    {
        _rt = rt;
        _fb.SuppressSoftKeyboard = true;
        _fbOutput = new LumosLinuxFbDisplayOutput("/dev/fb1");
        _usbOutput = new LumosUsbDisplayServerOutput(LumosDesktopProtocol.DefaultPort, lowRamMode);
        LumosClipboardStore.LocalChanged += OnLocalClipboardChanged;
    }

    private void OnLocalClipboardChanged(LumosClipboardData data)
    {
        ILumosDisplayOutput? output = ActiveOutput;
        if (output is null) return;
        if (data.Kind == LumosClipboardKind.Text && !String.IsNullOrEmpty(data.Text))
        {
            output.SendClipboard((Byte)LumosClipboardKind.Text, System.Text.Encoding.UTF8.GetBytes(data.Text));
            ShowDesktopToast("Text copied");
        }
        else if (data.Kind == LumosClipboardKind.ImagePng && data.ImagePngBytes is { Length: > 0 })
        {
            output.SendClipboard((Byte)LumosClipboardKind.ImagePng, data.ImagePngBytes);
            ShowDesktopToast("Image copied");
        }
        else if (data.Kind == LumosClipboardKind.FilePath && !String.IsNullOrEmpty(data.FilePath))
        {
            String name = Path.GetFileName(data.FilePath);
            ShowDesktopToast(data.IsCut ? $"Cut {name}" : $"Copied {name}");
        }
    }

    private void ShowDesktopToast(String message)
    {
        _desktopToastText = message;
        _desktopToastExpireMs = Environment.TickCount64 + 2400;
        _dirty = true;
    }

    public void Start()
    {
        _usbOutput.Start();
    }

    public void MarkDirty() => _dirty = true;

    public void PollIdle(Int64 nowMs)
    {
        _fbOutput.PollHotplug(nowMs);
        _usbOutput.EnsureUsbLinkLocalAddressIfNeeded(nowMs);
        if (ActiveOutput is not null)
        {
            _dirty = true;
        }
    }

    /// <summary>
    /// Called when the user holds the phone's capacitive or soft center (Home/Start) button
    /// OR holds the Desktop Super (Windows/Meta) key (&gt;= 450 ms).
    /// </summary>
    public void ToggleMultitaskSplitView()
    {
        if (_rt.IsLockedForDesktop) return;

        _topDrawerOpen = false;
        _bottomDrawerOpen = false;
        _bottomHintVisible = false;
        _contextMenuAppId = null;
        _splitPickerPane = -1;

        if (_mode == DesktopViewMode.SplitMultitask)
        {
            String survivor = _splitFocusedPane == 0 ? _splitLeftAppId : _splitRightAppId;
            OpenAppSingle(survivor);
        }
        else
        {
            EnterSplitMultitask(_activeAppId, null);
        }

        _dirty = true;
    }

    public void EnterSplitMultitask(String? leftAppId, String? rightAppId)
    {
        String left = NormalizeDesktopAppId(leftAppId, fallback: FindBestDefaultLeftApp());
        String right = NormalizeDesktopAppId(rightAppId, fallback: FindBestDefaultRightApp(left));
        if (left.Equals(right, StringComparison.OrdinalIgnoreCase))
        {
            right = left.Equals("notes", StringComparison.OrdinalIgnoreCase) ? "calculator" : "notes";
        }

        _splitLeftAppId = left;
        _splitRightAppId = right;
        _ = EnsureAppInstance(_splitLeftAppId);
        _ = EnsureAppInstance(_splitRightAppId);
        _splitFocusedPane = 0;
        _splitPickerPane = -1;
        _mode = DesktopViewMode.SplitMultitask;
        _modeBeforeStart = DesktopViewMode.SplitMultitask;
        _topDrawerOpen = false;
        _bottomDrawerOpen = false;
        _contextMenuAppId = null;
        _dirty = true;
    }

    public void Tick(Int64 nowMs)
    {
        _fbOutput.PollHotplug(nowMs);
        ILumosDisplayOutput? output = ActiveOutput;
        if (output is null)
        {
            if (_wasConnected)
            {
                _wasConnected = false;
                _topDrawerOpen = false;
                _bottomDrawerOpen = false;
                _bottomHintVisible = false;
                _superDownMs = 0;
            }

            return;
        }

        if (!output.IsHandshakeReady)
        {
            return;
        }

        Boolean vectorMode = output.SupportsVectorDisplayList;
        if (!_wasConnected || output.ConsumeGeometryChanged() || _fb.Width != output.Width || _fb.Height != output.Height)
        {
            _wasConnected = true;
            _fb.OpenDesktopOffscreen(output.Width, output.Height, output.Scale, shareFontsFrom: _rt.Fb, skipBackbufferAlloc: vectorMode);
            _dirty = true;
        }

        // Drain clipboard updates synced from companion host BEFORE processing Ctrl+V input!
        while (output.TryDequeueClipboard(out Byte clipKind, out Byte[] clipData))
        {
            LumosClipboardStore.SetFromRemote(clipKind, clipData);
        }

        // Drain all queued desktop input events
        while (output.TryDequeueInput(out LumosDesktopInputEvent ev))
        {
            HandleInputEvent(ev, nowMs);
        }

        // Check OS Super-key hold (>= 450 ms) -> Side-by-Side 2-App Multitask View!
        if (_superDownMs > 0 && !_superLongHandled && (nowMs - _superDownMs) >= 450)
        {
            _superLongHandled = true;
            ToggleMultitaskSplitView();
        }

        // Hot-edge dwell timers (only when unlocked!)
        if (!_rt.IsLockedForDesktop)
        {
            if (_bottomEdgeHoverStartMs > 0 && !_bottomDrawerOpen && (nowMs - _bottomEdgeHoverStartMs) >= 180)
            {
                _bottomDrawerOpen = true;
                _bottomDrawerScrollX = 0;
                _topDrawerOpen = false;
                _contextMenuAppId = null;
                _bottomEdgeHoverStartMs = 0;
                CaptureOpenAppThumbnails();
                _dirty = true;
            }

            if (_topEdgeHoverStartMs > 0 && !_topDrawerOpen && (nowMs - _topEdgeHoverStartMs) >= 160)
            {
                _topDrawerOpen = true;
                _topDrawerLeftScrollY = 0;
                _topDrawerRightScrollY = 0;
                _bottomDrawerOpen = false;
                _bottomHintVisible = false;
                _contextMenuAppId = null;
                _topEdgeHoverStartMs = 0;
                _dirty = true;
            }
        }
        else
        {
            _topDrawerOpen = false;
            _bottomDrawerOpen = false;
            _bottomHintVisible = false;
            _bottomEdgeHoverStartMs = 0;
            _topEdgeHoverStartMs = 0;
        }

        // Smooth drawer animations (~140 ms)
        if (_lastAnimTickMs == 0) _lastAnimTickMs = nowMs;
        Single dt = Math.Clamp((nowMs - _lastAnimTickMs) / 1000.0f, 0.004f, 0.050f);
        _lastAnimTickMs = nowMs;
        Single animSpeed = _rt.ReducedMotion ? 100.0f : 7.5f;

        Single targetTop = _topDrawerOpen ? 1.0f : 0.0f;
        if (MathF.Abs(_topDrawerAnim - targetTop) > 0.002f)
        {
            _topDrawerAnim = StepToward(_topDrawerAnim, targetTop, dt * animSpeed);
            _dirty = true;
        }
        else
        {
            _topDrawerAnim = targetTop;
        }

        Single targetBot = _bottomDrawerOpen ? 1.0f : 0.0f;
        if (MathF.Abs(_bottomDrawerAnim - targetBot) > 0.002f)
        {
            _bottomDrawerAnim = StepToward(_bottomDrawerAnim, targetBot, dt * animSpeed);
            _dirty = true;
        }
        else
        {
            _bottomDrawerAnim = targetBot;
        }

        // Silky 60 Hz eased horizontal Start scroll interpolation
        _startScrollTargetX = Math.Clamp(_startScrollTargetX, 0f, _startMaxScrollX);
        if (MathF.Abs(_startScrollTargetX - _startScrollSmoothX) > 0.5f)
        {
            Single factor = _rt.ReducedMotion ? 1.0f : MathF.Min(1.0f, dt * 16.0f);
            _startScrollSmoothX += (_startScrollTargetX - _startScrollSmoothX) * factor;
            _startScrollX = (Int32)MathF.Round(_startScrollSmoothX);
            _dirty = true;
        }
        else if (_startScrollX != (Int32)MathF.Round(_startScrollTargetX))
        {
            _startScrollSmoothX = _startScrollTargetX;
            _startScrollX = (Int32)MathF.Round(_startScrollSmoothX);
            _dirty = true;
        }

        if (_desktopToastExpireMs > 0 && nowMs >= _desktopToastExpireMs)
        {
            _desktopToastExpireMs = 0;
            _desktopToastText = String.Empty;
            _dirty = true;
        }

        // Tick visible running desktop apps (Browser WPE, Clock, Compass, Battery, etc.)
        if (!_rt.IsLockedForDesktop)
        {
            if (_mode == DesktopViewMode.SingleApp && _activeAppId is not null)
            {
                DesktopAppInstance? inst = FindAppInstance(_activeAppId);
                if (inst is not null)
                {
                    if (inst.Host.NeedsPeriodicTick && nowMs - _lastPeriodicMs >= 80)
                    {
                        inst.Host.Tick();
                        _dirty = true;
                    }

                    if (inst.Host.ConsumeAsyncDirty())
                    {
                        _dirty = true;
                    }
                }
            }
            else if (_mode == DesktopViewMode.SplitMultitask)
            {
                DesktopAppInstance? left = FindAppInstance(_splitLeftAppId);
                DesktopAppInstance? right = FindAppInstance(_splitRightAppId);
                if (nowMs - _lastPeriodicMs >= 80)
                {
                    if (left is not null && left.Host.NeedsPeriodicTick) { left.Host.Tick(); _dirty = true; }
                    if (right is not null && right.Host.NeedsPeriodicTick) { right.Host.Tick(); _dirty = true; }
                }

                if ((left?.Host.ConsumeAsyncDirty() ?? false) || (right?.Host.ConsumeAsyncDirty() ?? false))
                {
                    _dirty = true;
                }
            }
        }

        // Periodic 1 Hz clock / battery / status / live-tile change detection (only redraw when visible state changed!)
        if (nowMs - _lastPeriodicMs >= 1000)
        {
            _lastPeriodicMs = nowMs;
            Int32 visHash = ComputePeriodicVisualHash();
            if (visHash != _lastPeriodicVisualHash)
            {
                _lastPeriodicVisualHash = visHash;
                _dirty = true;
            }
        }

        // Notify companion client of lock/mode changes
        Boolean locked = _rt.IsLockedForDesktop;
        Byte modeByte = (Byte)_mode;
        if (locked != _lastReportedLocked || modeByte != _lastReportedMode || _openApps.Count != _lastReportedOpenCount)
        {
            _lastReportedLocked = locked;
            _lastReportedMode = modeByte;
            _lastReportedOpenCount = _openApps.Count;
            output.SendStatus(locked, modeByte, _openApps.Count);
            _dirty = true;
        }

        // Render and stream frame delta (or LD02 vector display list) at up to 60 FPS when dirty
        if (_dirty && (nowMs - _lastFrameMs >= 16))
        {
            _lastFrameMs = nowMs;
            _dirty = false;
            if (vectorMode)
            {
                _dlWriter.Reset(_fb.Width, _fb.Height);
                _fb.BeginVectorRecording(_dlWriter, recordOnly: true, supportsRemoteVideo: output.SupportsRemoteVideo);
                try
                {
                    RenderDesktopFrame();
                }
                finally
                {
                    _fb.EndVectorRecording();
                }

                output.PresentDisplayList(_dlWriter);
            }
            else
            {
                RenderDesktopFrame();
                output.PresentFrame(_fb.BackbufferSpan, _fb.Width, _fb.Height);
            }
        }
    }

    /// <summary>
    /// Renders a deterministic offscreen PNG snapshot of the current desktop view for self-tests and inspection.
    /// </summary>
    public Boolean RenderSnapshotToPng(String outPngPath, Int32 width = 1280, Int32 height = 720, Single scale = 1.0f)
    {
        _fb.OpenDesktopOffscreen(width, height, scale, shareFontsFrom: _rt.Fb);
        RenderDesktopFrame();
        return _fb.SaveBackbufferPng(outPngPath);
    }

    public void SetSnapshotStateForTest(
        DesktopViewMode mode,
        Boolean topDrawerOpen = false,
        Boolean bottomDrawerOpen = false,
        Boolean showLockPin = false,
        Boolean startEditMode = false,
        String? singleAppId = null)
    {
        _mode = mode;
        _topDrawerOpen = topDrawerOpen;
        _topDrawerAnim = topDrawerOpen ? 1.0f : 0.0f;
        _bottomDrawerOpen = bottomDrawerOpen;
        _bottomDrawerAnim = bottomDrawerOpen ? 1.0f : 0.0f;
        _desktopPinPromptOpen = showLockPin;
        _startEditMode = startEditMode;
        if (mode == DesktopViewMode.SplitMultitask)
        {
            _ = EnsureAppInstance(_splitLeftAppId);
            _ = EnsureAppInstance(_splitRightAppId);
        }
        else if (mode == DesktopViewMode.SingleApp)
        {
            _activeAppId = singleAppId ?? _activeAppId ?? "notes";
            _ = EnsureAppInstance(_activeAppId);
        }

        if (bottomDrawerOpen)
        {
            _ = EnsureAppInstance("notes");
            _ = EnsureAppInstance("calculator");
            _ = EnsureAppInstance("weather");
            RenderAppsOnceForThumbnails();
            CaptureOpenAppThumbnails();
        }
    }

    private void RenderAppsOnceForThumbnails()
    {
        LiteTheme th = LiteUiPrimitives.ResolveTheme(_rt.IsDark, _rt.AccentIdx);
        Int32 barH = DesktopStatusBarH;
        Int32 viewH = Math.Max(200, _fb.Height - barH);
        for (Int32 i = 0; i < _openApps.Count; i++)
        {
            DesktopAppInstance inst = _openApps[i];
            inst.Canvas.OpenDesktopOffscreen(_fb.Width, viewH, _fb.Scale, shareFontsFrom: _fb);
            inst.Hits.Clear();
            inst.Host.Render(inst.Canvas, inst.Hits, th, overrideBarH: 0, overrideNavH: 0);
        }
    }

    private Int32 ComputePeriodicVisualHash()
    {
        HashCode hc = new();
        hc.Add(LumosClockSettings.FormatTime(LumosClockSettings.GetLocalNow()), StringComparer.Ordinal);
        hc.Add(_rt.BatteryPercent);
        hc.Add(_rt.BatteryCharging);
        hc.Add(_rt.WifiOn);
        hc.Add(_rt.IsDark);
        hc.Add(_rt.AccentIdx);
        hc.Add(_rt.WiredHeadsetConnected);
        hc.Add(LumosAlsaAudioEngine.GetActiveOutputKey(), StringComparer.Ordinal);
        hc.Add(LumosBluetoothA2dpStreamer.IsConnected);
        hc.Add(LumosCompanionAudioBridge.IsCompanionConnected);
        hc.Add(_rt.IsLockedForDesktop);
        if (_rt.IsLockedForDesktop)
        {
            (_, Int64 cooldownSec) = LumosPinAttemptTracker.GetStatus();
            hc.Add(cooldownSec);
        }

        if (_mode == DesktopViewMode.Start)
        {
            _rt.RefreshLiveTileMetricsIfStale();
            LumuiLiveCardData? wx = LumuiLiveDataHub.Get("weather");
            LumuiLiveCardData? cal = LumuiLiveDataHub.Get("calendar");
            LumuiLiveCardData? vid = LumuiLiveDataHub.Get("video");
            LumuiLiveCardData? ph = LumuiLiveDataHub.Get("photos");
            hc.Add(wx?.PrimaryMetric, StringComparer.Ordinal);
            hc.Add(cal?.PrimaryMetric, StringComparer.Ordinal);
            hc.Add(vid?.PrimaryMetric, StringComparer.Ordinal);
            hc.Add(vid?.TertiaryLine, StringComparer.Ordinal);
            hc.Add(ph?.PrimaryMetric, StringComparer.Ordinal);
        }

        return hc.ToHashCode();
    }

    private Boolean ActiveViewHasHoverVisuals()
    {
        if (_topDrawerOpen || _bottomDrawerOpen || _contextMenuAppId is not null ||
            _appContextItems is { Count: > 0 } || _splitPickerPane >= 0 || _startEditMode)
        {
            return true;
        }

        if (_mode == DesktopViewMode.Start && LumosPresentationRegistry.Current.IsAuraDesktop)
        {
            return false;
        }

        if (_mode == DesktopViewMode.SingleApp)
        {
            return _mouseY <= DesktopStatusBarH + _fb.Sc(4);
        }

        if (_mode == DesktopViewMode.SplitMultitask)
        {
            return _mouseY <= DesktopStatusBarH + _fb.Sc(4) ||
                   (_mouseX >= _splitDivX - 8 && _mouseX <= _splitDivX + _splitDivW + 8);
        }

        return true;
    }

    private Int32 DesktopStatusBarH => _fb.Sc(LumosPresentationRegistry.Current.DesktopStatusBarDp);

    private static Single StepToward(Single current, Single target, Single maxDelta)
    {
        if (current < target) return MathF.Min(target, current + maxDelta);
        return MathF.Max(target, current - maxDelta);
    }

    // =========================================================================
    // INPUT HANDLING (Mouse, Hot-Edges, Scroll Wheel, Keyboard, Super Key Hold)
    // =========================================================================
    private void HandleInputEvent(in LumosDesktopInputEvent ev, Int64 nowMs)
    {
        switch (ev.Kind)
        {
            case LumosDesktopInputKind.Resize:
                _fb.OpenDesktopOffscreen(ev.X, ev.Y, ev.DeltaOrKey / 100.0f, shareFontsFrom: _rt.Fb, skipBackbufferAlloc: ActiveOutput?.SupportsVectorDisplayList == true);
                _dirty = true;
                break;

            case LumosDesktopInputKind.Disconnect:
                _mouseLeftDown = false;
                _draggingSplitDivider = false;
                _draggingVolSlider = false;
                _draggingBrtSlider = false;
                _superDownMs = 0;
                break;

            case LumosDesktopInputKind.SuperKeyDown:
                if (_superDownMs == 0)
                {
                    _superDownMs = nowMs;
                    _superLongHandled = false;
                }

                break;

            case LumosDesktopInputKind.SuperKeyUp:
                if (_superDownMs > 0)
                {
                    Boolean wasLong = _superLongHandled;
                    _superDownMs = 0;
                    _superLongHandled = false;
                    if (!wasLong && !_rt.IsLockedForDesktop)
                    {
                        ToggleStartScreen();
                    }
                }

                break;

            case LumosDesktopInputKind.PointerMove:
                HandlePointerMove(ev.X, ev.Y, nowMs);
                break;

            case LumosDesktopInputKind.PointerDown:
                HandlePointerDown(ev.X, ev.Y, ev.Button, nowMs);
                break;

            case LumosDesktopInputKind.PointerUp:
                HandlePointerUp(ev.X, ev.Y, ev.Button);
                break;

            case LumosDesktopInputKind.PointerWheel:
                HandlePointerWheel(ev.X, ev.Y, ev.DeltaOrKey, ev.Modifiers);
                break;

            case LumosDesktopInputKind.KeyDown:
                HandleKeyDown((LumosDesktopKey)ev.DeltaOrKey, ev.Modifiers);
                break;

            case LumosDesktopInputKind.TextChar:
                HandleTextChar(ev.TextChar);
                break;
        }
    }

    private void ToggleStartScreen()
    {
        _topDrawerOpen = false;
        _bottomDrawerOpen = false;
        _bottomHintVisible = false;
        _contextMenuAppId = null;
        _splitPickerPane = -1;

        if (_mode == DesktopViewMode.Start || _mode == DesktopViewMode.AllApps)
        {
            if (_modeBeforeStart == DesktopViewMode.SplitMultitask)
            {
                _mode = DesktopViewMode.SplitMultitask;
            }
            else if (_activeAppId is not null && FindAppInstance(_activeAppId) is not null)
            {
                _mode = DesktopViewMode.SingleApp;
            }
        }
        else
        {
            _modeBeforeStart = _mode;
            _mode = DesktopViewMode.Start;
            _startSearchQuery = String.Empty;
        }

        _dirty = true;
    }

    private void HandlePointerMove(Int32 x, Int32 y, Int64 nowMs)
    {
        Int32 stepX = x - _lastDragX;
        Int32 stepY = y - _lastDragY;
        _mouseX = x;
        _mouseY = y;
        _lastDragX = x;
        _lastDragY = y;

        if (_rt.IsLockedForDesktop)
        {
            Int32 lockSig = ComputeHoverSignature(x, y);
            if (lockSig != _lastHoverSig)
            {
                _lastHoverSig = lockSig;
                _dirty = true;
            }

            return;
        }

        // Interactive slider drags inside expanded Top Status Action Center
        if (_draggingVolSlider && _volSliderW > 0)
        {
            Int32 pct = Math.Clamp(((x - _volSliderX) * 100) / _volSliderW, 0, 100);
            _rt.SetVolumeFromDesktop(pct);
            _dirty = true;
            return;
        }

        if (_draggingBrtSlider && _brtSliderW > 0)
        {
            Int32 pct = Math.Clamp(((x - _brtSliderX) * 100) / _brtSliderW, 5, 100);
            _rt.SetBrightnessFromDesktop(pct);
            _dirty = true;
            return;
        }

        // Interactive Split Multitask center divider resize
        if (_draggingSplitDivider)
        {
            if (Math.Abs(x - _downX) > 4) _mouseDragged = true;
            Single raw = (Single)x / Math.Max(200, _fb.Width);
            _splitDragPreviewRatio = Math.Clamp(raw, 0.10f, 0.90f);
            if (_splitDragPreviewRatio >= 0.25f && _splitDragPreviewRatio <= 0.75f)
            {
                _splitRatio = _splitDragPreviewRatio;
            }

            _dirty = true;
            return;
        }

        // Hot-edge detection when not dragging
        if (!_mouseLeftDown)
        {
            Int32 h = _fb.Height;
            Int32 topHotY = Math.Max(3, _fb.Sc(4));
            Int32 botHotY = h - Math.Max(4, _fb.Sc(5));

            // Top hot-edge -> expand top status bar into Action Center
            if (y <= topHotY && !_topDrawerOpen)
            {
                if (_topEdgeHoverStartMs == 0) _topEdgeHoverStartMs = nowMs;
            }
            else if (y > DesktopStatusBarH + _fb.Sc(8))
            {
                _topEdgeHoverStartMs = 0;
            }

            // Bottom hot-edge -> reveal bottom expander & open Open Apps switcher
            if (y >= botHotY && !_bottomDrawerOpen)
            {
                if (!_bottomHintVisible)
                {
                    _bottomHintVisible = true;
                    _dirty = true;
                }

                if (_bottomEdgeHoverStartMs == 0) _bottomEdgeHoverStartMs = nowMs;
            }
            else
            {
                _bottomEdgeHoverStartMs = 0;
                if (_bottomHintVisible && !_bottomDrawerOpen && y < h - _fb.Sc(42))
                {
                    _bottomHintVisible = false;
                    _dirty = true;
                }
            }
        }
        else
        {
            if (Math.Abs(x - _downX) > 6 || Math.Abs(y - _downY) > 6)
            {
                _mouseDragged = true;
            }

            if (_mouseDragged && _topDrawerOpen && stepY != 0)
            {
                if (x >= _topDrawerSplitX && _topDrawerRightMaxScrollY > 0)
                {
                    _topDrawerRightScrollY = Math.Clamp(_topDrawerRightScrollY - stepY, 0, _topDrawerRightMaxScrollY);
                }
                else if (_topDrawerLeftMaxScrollY > 0)
                {
                    _topDrawerLeftScrollY = Math.Clamp(_topDrawerLeftScrollY - stepY, 0, _topDrawerLeftMaxScrollY);
                }
                else if (_topDrawerRightMaxScrollY > 0)
                {
                    _topDrawerRightScrollY = Math.Clamp(_topDrawerRightScrollY - stepY, 0, _topDrawerRightMaxScrollY);
                }

                _dirty = true;
                return;
            }

            if (_mouseDragged && _bottomDrawerOpen && stepX != 0)
            {
                _bottomDrawerScrollX = Math.Clamp(_bottomDrawerScrollX - stepX, 0, _bottomDrawerMaxScrollX);
                _dirty = true;
                return;
            }

            if (_mouseDragged && !_topDrawerOpen && !_bottomDrawerOpen)
            {
                // Desktop Start direct drag-and-drop tile reordering!
                if (_mode == DesktopViewMode.Start && !String.IsNullOrEmpty(_dragTileAppId))
                {
                    _dragTileActive = true;
                    _dragTileHoverAppId = null;
                    for (Int32 i = _startCards.Count - 1; i >= 0; i--)
                    {
                        DesktopTileCard c = _startCards[i];
                        if (c.IsPinned && !c.AppId.Equals(_dragTileAppId, StringComparison.OrdinalIgnoreCase) &&
                            x >= c.X && x <= c.X + c.W && y >= c.Y && y <= c.Y + c.H)
                        {
                            _dragTileHoverAppId = c.AppId;
                            break;
                        }
                    }

                    // Gentle edge auto-scroll when dragging near left/right edges
                    if (x < _fb.Sc(64) && _startScrollTargetX > 0f)
                    {
                        _startScrollTargetX = Math.Max(0f, _startScrollTargetX - _fb.Sc(14));
                    }
                    else if (x > _fb.Width - _fb.Sc(64) && _startScrollTargetX < _startMaxScrollX)
                    {
                        _startScrollTargetX = Math.Min(_startMaxScrollX, _startScrollTargetX + _fb.Sc(14));
                    }

                    _dirty = true;
                    return;
                }

                if (_mode == DesktopViewMode.Start && stepX != 0)
                {
                    _startScrollTargetX = Math.Clamp(_startScrollTargetX - stepX, 0f, _startMaxScrollX);
                    _startScrollSmoothX = _startScrollTargetX;
                    _startScrollX = (Int32)MathF.Round(_startScrollSmoothX);
                    _dirty = true;
                    return;
                }

                if (_mode == DesktopViewMode.AllApps && stepY != 0)
                {
                    _allAppsScrollY = Math.Clamp(_allAppsScrollY - stepY, 0, _allAppsMaxScrollY);
                    _dirty = true;
                    return;
                }

                if (_mode == DesktopViewMode.SingleApp && _activeAppId is not null && _activeDragPane == 0)
                {
                    DesktopAppInstance? inst = FindAppInstance(_activeAppId);
                    if (inst is not null)
                    {
                        Int32 ly = y - DesktopStatusBarH;
                        if (!inst.Host.TryDragMove(x, ly, x - _downX, y - _downY) && stepY != 0)
                        {
                            inst.Host.OnVerticalScroll(stepY);
                        }

                        _dirty = true;
                        return;
                    }
                }

                if (_mode == DesktopViewMode.SplitMultitask && _activeDragPane >= 0)
                {
                    String id = _activeDragPane == 0 ? _splitLeftAppId : _splitRightAppId;
                    Int32 vx = _activeDragPane == 0 ? _splitLeftViewX : _splitRightViewX;
                    Int32 vy = _activeDragPane == 0 ? _splitLeftViewY : _splitRightViewY;
                    DesktopAppInstance? inst = FindAppInstance(id);
                    if (inst is not null)
                    {
                        if (!inst.Host.TryDragMove(x - vx, y - vy, x - _downX, y - _downY) && stepY != 0)
                        {
                            inst.Host.OnVerticalScroll(stepY);
                        }

                        _dirty = true;
                        return;
                    }
                }
            }
        }

        // Zero-waste hover tracking: only repaint when pointer enters/leaves a hit box that actually renders hover visuals!
        if (ActiveViewHasHoverVisuals())
        {
            Int32 hoverSig = ComputeHoverSignature(x, y);
            if (hoverSig != _lastHoverSig)
            {
                _lastHoverSig = hoverSig;
                _dirty = true;
            }
        }
        else if (_lastHoverSig != -1)
        {
            _lastHoverSig = -1;
        }
    }

    private Int32 ComputeHoverSignature(Int32 x, Int32 y)
    {
        for (Int32 i = _hits.Count - 1; i >= 0; i--)
        {
            DesktopHit h = _hits[i];
            if (x >= h.X && x < h.X + h.W && y >= h.Y && y < h.Y + h.H)
            {
                return (i << 8) ^ (h.Action.GetHashCode(StringComparison.Ordinal) & 0xFF);
            }
        }

        return -1;
    }

    private void HandlePointerDown(Int32 x, Int32 y, Int32 button, Int64 nowMs)
    {
        _mouseX = x;
        _mouseY = y;
        _downX = x;
        _downY = y;
        _lastDragX = x;
        _lastDragY = y;
        _mouseDragged = false;
        _activeDragPane = -1;

        if (button == 0) _mouseLeftDown = true;

        if (_rt.IsLockedForDesktop)
        {
            if (!_desktopPinPromptOpen)
            {
                if (_rt.IsPinRequiredForDesktop)
                {
                    _desktopPinPromptOpen = true;
                    _desktopPinBuffer = String.Empty;
                    _desktopPinError = String.Empty;
                }
                else
                {
                    _rt.UnlockFromDesktop();
                }

                _dirty = true;
                return;
            }

            if (button == 0)
            {
                DispatchDesktopHitAt(x, y);
            }

            return;
        }

        // Right-click inside a hosted app -> app context menu (Copy image, Copy/Cut/Paste files, etc.)
        if (button == 1 && !_topDrawerOpen && !_bottomDrawerOpen && _mode is DesktopViewMode.SingleApp or DesktopViewMode.SplitMultitask)
        {
            _contextMenuAppId = null;
            DesktopAppInstance? targetInst = null;
            Int32 lx = 0, ly = 0;
            if (_mode == DesktopViewMode.SingleApp && _activeAppId is not null && y >= DesktopStatusBarH)
            {
                targetInst = FindAppInstance(_activeAppId);
                lx = x;
                ly = y - DesktopStatusBarH;
            }
            else if (_mode == DesktopViewMode.SplitMultitask)
            {
                if (x >= _splitLeftViewX && x < _splitLeftViewX + _splitLeftViewW && y >= _splitLeftViewY && y < _splitLeftViewY + _splitLeftViewH)
                {
                    _splitFocusedPane = 0;
                    targetInst = FindAppInstance(_splitLeftAppId);
                    lx = x - _splitLeftViewX;
                    ly = y - _splitLeftViewY;
                }
                else if (x >= _splitRightViewX && x < _splitRightViewX + _splitRightViewW && y >= _splitRightViewY && y < _splitRightViewY + _splitRightViewH)
                {
                    _splitFocusedPane = 1;
                    targetInst = FindAppInstance(_splitRightAppId);
                    lx = x - _splitRightViewX;
                    ly = y - _splitRightViewY;
                }
            }

            IReadOnlyList<LumosContextMenuItem>? appItems = targetInst?.Host.GetContextMenuAt(lx, ly);
            if (targetInst is not null && appItems is { Count: > 0 })
            {
                _appContextTarget = targetInst;
                _appContextItems = appItems;
                _appContextLocalX = lx;
                _appContextLocalY = ly;
                Int32 estH = appItems.Count * _fb.Sc(40) + _fb.Sc(8);
                _appContextX = Math.Clamp(x, _fb.Sc(12), Math.Max(_fb.Sc(12), _fb.Width - _fb.Sc(230)));
                _appContextY = Math.Clamp(y, DesktopStatusBarH + _fb.Sc(8), Math.Max(DesktopStatusBarH + _fb.Sc(8), _fb.Height - estH - _fb.Sc(8)));
            }
            else if (targetInst is not null && targetInst.Host.TryHandleLongPress(lx, ly))
            {
                // Right-click = phone long-press fallback on screens without custom desktop menu!
                _appContextItems = null;
                _appContextTarget = null;
            }
            else
            {
                _appContextItems = null;
                _appContextTarget = null;
            }

            _dirty = true;
            return;
        }

        // Right-click on Start: pinned tiles enter smartphone-consistent Edit Mode (corner badges!),
        // unpinned / All Apps tiles open quick Pin/Split menu.
        if (button == 1 && !_topDrawerOpen && !_bottomDrawerOpen && _mode is DesktopViewMode.Start or DesktopViewMode.AllApps)
        {
            _appContextItems = null;
            _appContextTarget = null;
            for (Int32 i = _startCards.Count - 1; i >= 0; i--)
            {
                DesktopTileCard c = _startCards[i];
                if (x >= c.X && x <= c.X + c.W && y >= c.Y && y <= c.Y + c.H)
                {
                    if (_mode == DesktopViewMode.Start && c.IsPinned)
                    {
                        _startEditMode = true;
                        _contextMenuAppId = null;
                        AnnounceAccessibility($"Editing Start tiles. {ResolveAppName(c.AppId)} selected. Drag to move or use corner buttons to resize or unpin.");
                        _dirty = true;
                        return;
                    }

                    _contextMenuAppId = c.AppId;
                    _contextMenuIsPinned = c.IsPinned;
                    _contextMenuX = Math.Clamp(x, _fb.Sc(12), Math.Max(_fb.Sc(12), _fb.Width - _fb.Sc(230)));
                    _contextMenuY = Math.Clamp(y, DesktopStatusBarH + _fb.Sc(8), Math.Max(DesktopStatusBarH + _fb.Sc(8), _fb.Height - _fb.Sc(240)));
                    _dirty = true;
                    return;
                }
            }

            _contextMenuAppId = null;
            _startEditMode = false;
            _dirty = true;
            return;
        }

        // Middle-click on an Open Apps drawer card closes that app immediately
        if (button == 2 && _bottomDrawerOpen)
        {
            for (Int32 i = _hits.Count - 1; i >= 0; i--)
            {
                DesktopHit h = _hits[i];
                if (h.Action == "switch_app" && !String.IsNullOrEmpty(h.Arg) &&
                    x >= h.X && x <= h.X + h.W && y >= h.Y && y <= h.Y + h.H)
                {
                    CloseOpenApp(h.Arg);
                    _dirty = true;
                    return;
                }
            }

            return;
        }

        if (button != 0) return;

        // Check volume / brightness sliders inside expanded top Action Center
        if (_topDrawerOpen)
        {
            for (Int32 i = _hits.Count - 1; i >= 0; i--)
            {
                DesktopHit h = _hits[i];
                if (x >= h.X && x <= h.X + h.W && y >= h.Y && y <= h.Y + h.H)
                {
                    if (h.Action == "vol_slider")
                    {
                        _draggingVolSlider = true;
                        _volSliderX = h.X;
                        _volSliderW = Math.Max(1, h.W);
                        _rt.SetVolumeFromDesktop(Math.Clamp(((x - _volSliderX) * 100) / _volSliderW, 0, 100));
                        _dirty = true;
                        return;
                    }

                    if (h.Action == "brt_slider")
                    {
                        _draggingBrtSlider = true;
                        _brtSliderX = h.X;
                        _brtSliderW = Math.Max(1, h.W);
                        _rt.SetBrightnessFromDesktop(Math.Clamp(((x - _brtSliderX) * 100) / _brtSliderW, 5, 100));
                        _dirty = true;
                        return;
                    }
                }
            }
        }

        // Check hosted app Volume / Brightness sliders (e.g., Settings Sound & Display sliders!)
        if (!_topDrawerOpen && !_bottomDrawerOpen && _appContextItems is null && _contextMenuAppId is null && _splitPickerPane < 0 &&
            _mode is DesktopViewMode.SingleApp or DesktopViewMode.SplitMultitask)
        {
            if (_appVolW > 0 && _appVolH > 0 && x >= _appVolX && x <= _appVolX + _appVolW && y >= _appVolY && y <= _appVolY + _appVolH)
            {
                _draggingVolSlider = true;
                _volSliderX = _appVolX;
                _volSliderW = Math.Max(1, _appVolW);
                _rt.SetVolumeFromDesktop(Math.Clamp(((x - _volSliderX) * 100) / _volSliderW, 0, 100));
                _dirty = true;
                return;
            }

            if (_appBrtW > 0 && _appBrtH > 0 && x >= _appBrtX && x <= _appBrtX + _appBrtW && y >= _appBrtY && y <= _appBrtY + _appBrtH)
            {
                _draggingBrtSlider = true;
                _brtSliderX = _appBrtX;
                _brtSliderW = Math.Max(1, _appBrtW);
                _rt.SetBrightnessFromDesktop(Math.Clamp(((x - _brtSliderX) * 100) / _brtSliderW, 5, 100));
                _dirty = true;
                return;
            }
        }

        // Check Split Multitask divider drag start
        if (_mode == DesktopViewMode.SplitMultitask && !_topDrawerOpen && !_bottomDrawerOpen && _splitPickerPane < 0)
        {
            if (x >= _splitDivX - _fb.Sc(6) && x <= _splitDivX + _splitDivW + _fb.Sc(6) &&
                y >= _splitDivY && y <= _splitDivY + _splitDivH)
            {
                _draggingSplitDivider = true;
                _splitDragPreviewRatio = _splitRatio;
                _dirty = true;
                return;
            }

            if (x >= _splitLeftViewX && x < _splitLeftViewX + _splitLeftViewW &&
                y >= _splitLeftViewY && y < _splitLeftViewY + _splitLeftViewH)
            {
                _splitFocusedPane = 0;
                _activeDragPane = 0;
                FindAppInstance(_splitLeftAppId)?.Host.TryBeginPointerDown(x - _splitLeftViewX, y - _splitLeftViewY);
                _dirty = true;
                return;
            }

            if (x >= _splitRightViewX && x < _splitRightViewX + _splitRightViewW &&
                y >= _splitRightViewY && y < _splitRightViewY + _splitRightViewH)
            {
                _splitFocusedPane = 1;
                _activeDragPane = 1;
                FindAppInstance(_splitRightAppId)?.Host.TryBeginPointerDown(x - _splitRightViewX, y - _splitRightViewY);
                _dirty = true;
                return;
            }
        }

        // Prime Start tile drag-and-drop on left button down over any pinned tile
        _dragTileAppId = null;
        _dragTileHoverAppId = null;
        _dragTileActive = false;
        _tabFocusActive = false;
        if (_mode == DesktopViewMode.Start && !_topDrawerOpen && !_bottomDrawerOpen && _contextMenuAppId is null && y >= DesktopStatusBarH)
        {
            for (Int32 i = _startCards.Count - 1; i >= 0; i--)
            {
                DesktopTileCard c = _startCards[i];
                if (c.IsPinned && x >= c.X && x <= c.X + c.W && y >= c.Y && y <= c.Y + c.H)
                {
                    // Don't hijack corner edit badge clicks!
                    Boolean overCornerBadge = _startEditMode &&
                        ((x >= c.X + c.W - _fb.Sc(34) && y <= c.Y + _fb.Sc(34)) ||
                         (x >= c.X + c.W - _fb.Sc(34) && y >= c.Y + c.H - _fb.Sc(34)) ||
                         (x <= c.X + _fb.Sc(34) && y <= c.Y + _fb.Sc(34)));
                    if (!overCornerBadge)
                    {
                        _dragTileAppId = c.AppId;
                        _dragTileW = c.W;
                        _dragTileH = c.H;
                        _dragTileOffX = x - c.X;
                        _dragTileOffY = y - c.Y;
                    }

                    break;
                }
            }
        }

        // Single full-screen app pointer-down forwarding
        if (_mode == DesktopViewMode.SingleApp && !_topDrawerOpen && !_bottomDrawerOpen && y >= DesktopStatusBarH && _activeAppId is not null)
        {
            _activeDragPane = 0;
            FindAppInstance(_activeAppId)?.Host.TryBeginPointerDown(x, y - DesktopStatusBarH);
        }

        _ = nowMs;
    }

    private void HandlePointerUp(Int32 x, Int32 y, Int32 button)
    {
        if (button != 0) return;
        _mouseLeftDown = false;

        if (_draggingVolSlider || _draggingBrtSlider)
        {
            _draggingVolSlider = false;
            _draggingBrtSlider = false;
            _dirty = true;
            return;
        }

        if (_dragTileActive && !String.IsNullOrEmpty(_dragTileAppId))
        {
            String srcId = _dragTileAppId;
            String? dstId = _dragTileHoverAppId;
            _dragTileAppId = null;
            _dragTileHoverAppId = null;
            _dragTileActive = false;
            if (!String.IsNullOrEmpty(dstId) && _rt.StartLayout.TryReorderTilesByAppId(srcId, dstId))
            {
                ShowDesktopToast($"Moved {ResolveAppName(srcId)}");
                AnnounceAccessibility($"Moved {ResolveAppName(srcId)}");
            }

            _dirty = true;
            return;
        }

        _dragTileAppId = null;
        _dragTileHoverAppId = null;
        _dragTileActive = false;

        if (_draggingSplitDivider)
        {
            Boolean moved = _mouseDragged;
            Single finalRatio = _splitDragPreviewRatio;
            _draggingSplitDivider = false;
            if (!moved)
            {
                _splitRatio = 0.5f;
            }
            else if (finalRatio < 0.16f)
            {
                OpenAppSingle(_splitRightAppId);
            }
            else if (finalRatio > 0.84f)
            {
                OpenAppSingle(_splitLeftAppId);
            }
            else if (MathF.Abs(finalRatio - 0.50f) < 0.04f)
            {
                _splitRatio = 0.50f;
            }
            else if (MathF.Abs(finalRatio - 0.333f) < 0.035f)
            {
                _splitRatio = 0.333f;
            }
            else if (MathF.Abs(finalRatio - 0.667f) < 0.035f)
            {
                _splitRatio = 0.667f;
            }
            else
            {
                _splitRatio = Math.Clamp(finalRatio, 0.25f, 0.75f);
            }

            _dirty = true;
            return;
        }

        if (_rt.IsLockedForDesktop) return;

        // End drag inside hosted app if dragging
        if (_mouseDragged)
        {
            if (_mode == DesktopViewMode.SingleApp && _activeDragPane == 0 && _activeAppId is not null)
            {
                FindAppInstance(_activeAppId)?.Host.TryDragEnd(x, y - DesktopStatusBarH);
            }
            else if (_mode == DesktopViewMode.SplitMultitask && _activeDragPane >= 0)
            {
                String id = _activeDragPane == 0 ? _splitLeftAppId : _splitRightAppId;
                Int32 vx = _activeDragPane == 0 ? _splitLeftViewX : _splitRightViewX;
                Int32 vy = _activeDragPane == 0 ? _splitLeftViewY : _splitRightViewY;
                FindAppInstance(id)?.Host.TryDragEnd(x - vx, y - vy);
            }

            _activeDragPane = -1;
            _dirty = true;
            return;
        }

        _activeDragPane = -1;

        // 1. Desktop shell chrome hits (Context Menu, Top Drawer, Bottom Drawer, Top Status Bar, Start/AllApps, Split Header/Picker)
        if (DispatchDesktopHitAt(x, y))
        {
            return;
        }

        // Clicking outside open overlays closes them cleanly
        if (_appContextItems is not null)
        {
            _appContextItems = null;
            _appContextTarget = null;
            _dirty = true;
            return;
        }

        if (_contextMenuAppId is not null)
        {
            _contextMenuAppId = null;
            _dirty = true;
            return;
        }

        if (_topDrawerOpen)
        {
            if (y > _topDrawerBottomY)
            {
                _topDrawerOpen = false;
                _dirty = true;
            }

            return;
        }

        if (_bottomDrawerOpen)
        {
            if (y < _bottomDrawerTopY)
            {
                _bottomDrawerOpen = false;
                _bottomHintVisible = false;
                _dirty = true;
            }

            return;
        }

        if (_splitPickerPane >= 0)
        {
            _splitPickerPane = -1;
            _dirty = true;
            return;
        }

        if (_startEditMode && _mode == DesktopViewMode.Start)
        {
            _startEditMode = false;
            AnnounceAccessibility("Exited Start tile editing");
            _dirty = true;
            return;
        }

        // 2. Forward click to hosted LUMOS app(s)
        if (_mode == DesktopViewMode.SingleApp && _activeAppId is not null && y >= DesktopStatusBarH)
        {
            DispatchAppClick(FindAppInstance(_activeAppId), x, y - DesktopStatusBarH);
        }
        else if (_mode == DesktopViewMode.SplitMultitask)
        {
            if (x >= _splitLeftViewX && x < _splitLeftViewX + _splitLeftViewW &&
                y >= _splitLeftViewY && y < _splitLeftViewY + _splitLeftViewH)
            {
                _splitFocusedPane = 0;
                DispatchAppClick(FindAppInstance(_splitLeftAppId), x - _splitLeftViewX, y - _splitLeftViewY);
            }
            else if (x >= _splitRightViewX && x < _splitRightViewX + _splitRightViewW &&
                     y >= _splitRightViewY && y < _splitRightViewY + _splitRightViewH)
            {
                _splitFocusedPane = 1;
                DispatchAppClick(FindAppInstance(_splitRightAppId), x - _splitRightViewX, y - _splitRightViewY);
            }
        }
    }

    private void DispatchAppClick(DesktopAppInstance? inst, Int32 lx, Int32 ly)
    {
        if (inst is null) return;
        for (Int32 i = inst.Hits.Count - 1; i >= 0; i--)
        {
            HitBox hb = inst.Hits[i];
            if (lx >= hb.X && lx <= hb.X + hb.W && ly >= hb.Y && ly <= hb.Y + hb.H)
            {
                if (hb.Action is LiteAction.KeyToggleShift or LiteAction.KeyToggleSymbols or LiteAction.KeyToggleAccents)
                {
                    _rt.HandleKeyboardLayerToggle(hb.Action);
                }
                else
                {
                    inst.Host.HandleAction(hb, lx, ly);
                }

                _dirty = true;
                return;
            }
        }

        _dirty = true;
    }

    private void HandlePointerWheel(Int32 x, Int32 y, Int32 delta, LumosDesktopModifiers mods)
    {
        if (_rt.IsLockedForDesktop) return;
        Int32 step = delta * _fb.Sc(44);
        if (step == 0) return;

        if (_topDrawerOpen)
        {
            if (x >= _topDrawerSplitX)
            {
                if (_topDrawerRightMaxScrollY > 0)
                {
                    _topDrawerRightScrollY = Math.Clamp(_topDrawerRightScrollY - step, 0, _topDrawerRightMaxScrollY);
                }
                else if (_topDrawerLeftMaxScrollY > 0)
                {
                    _topDrawerLeftScrollY = Math.Clamp(_topDrawerLeftScrollY - step, 0, _topDrawerLeftMaxScrollY);
                }
            }
            else
            {
                if (_topDrawerLeftMaxScrollY > 0)
                {
                    _topDrawerLeftScrollY = Math.Clamp(_topDrawerLeftScrollY - step, 0, _topDrawerLeftMaxScrollY);
                }
                else if (_topDrawerRightMaxScrollY > 0)
                {
                    _topDrawerRightScrollY = Math.Clamp(_topDrawerRightScrollY - step, 0, _topDrawerRightMaxScrollY);
                }
            }

            _dirty = true;
            return;
        }

        if (_bottomDrawerOpen)
        {
            _bottomDrawerScrollX = Math.Clamp(_bottomDrawerScrollX - step, 0, _bottomDrawerMaxScrollX);
            _dirty = true;
            return;
        }

        if (_splitPickerPane >= 0)
        {
            _splitPickerScrollPx = Math.Clamp(_splitPickerScrollPx - step, 0, _fb.Sc(640));
            _dirty = true;
            return;
        }

        if (_mode == DesktopViewMode.Start)
        {
            // Smooth horizontal Mosaic Start scrolling on mouse wheel
            _startScrollTargetX = Math.Clamp(_startScrollTargetX - (step * 1.6f), 0f, _startMaxScrollX);
            _dirty = true;
            return;
        }

        if (_mode == DesktopViewMode.AllApps)
        {
            _allAppsScrollY = Math.Clamp(_allAppsScrollY - step, 0, _allAppsMaxScrollY);
            _dirty = true;
            return;
        }

        if (_mode == DesktopViewMode.SingleApp && _activeAppId is not null)
        {
            DesktopAppInstance? inst = FindAppInstance(_activeAppId);
            if (inst is not null)
            {
                if ((mods & LumosDesktopModifiers.Shift) != 0) inst.Host.OnHorizontalScroll(step);
                else inst.Host.OnVerticalScroll(step);
                _dirty = true;
            }

            return;
        }

        if (_mode == DesktopViewMode.SplitMultitask)
        {
            String targetId = x < _splitDivX ? _splitLeftAppId : _splitRightAppId;
            DesktopAppInstance? inst = FindAppInstance(targetId);
            if (inst is not null)
            {
                if ((mods & LumosDesktopModifiers.Shift) != 0) inst.Host.OnHorizontalScroll(step);
                else inst.Host.OnVerticalScroll(step);
                _dirty = true;
            }
        }
    }

    private void HandleKeyDown(LumosDesktopKey key, LumosDesktopModifiers mods)
    {
        if (_rt.IsLockedForDesktop)
        {
            if (!_desktopPinPromptOpen)
            {
                if (_rt.IsPinRequiredForDesktop)
                {
                    _desktopPinPromptOpen = true;
                    _desktopPinBuffer = String.Empty;
                    _desktopPinError = String.Empty;
                }
                else
                {
                    _rt.UnlockFromDesktop();
                }

                _dirty = true;
                return;
            }

            if (key == LumosDesktopKey.Escape)
            {
                _desktopPinPromptOpen = false;
                _desktopPinBuffer = String.Empty;
                _desktopPinError = String.Empty;
                _dirty = true;
            }
            else if (key == LumosDesktopKey.Backspace && _desktopPinBuffer.Length > 0)
            {
                _desktopPinBuffer = _desktopPinBuffer[..^1];
                _dirty = true;
            }
            else if (key == LumosDesktopKey.Enter)
            {
                SubmitDesktopPin();
            }

            return;
        }

        // Ctrl+Space or Alt+Tab shortcuts for convenience alongside Super key & hot-edges
        if (key == LumosDesktopKey.Space && (mods & LumosDesktopModifiers.Ctrl) != 0)
        {
            ToggleStartScreen();
            return;
        }

        if (key == LumosDesktopKey.Tab && (mods & LumosDesktopModifiers.Alt) != 0)
        {
            _bottomDrawerOpen = !_bottomDrawerOpen;
            if (_bottomDrawerOpen)
            {
                _topDrawerOpen = false;
                CaptureOpenAppThumbnails();
            }

            _dirty = true;
            return;
        }

        if (key == LumosDesktopKey.Tab && (mods & LumosDesktopModifiers.Alt) == 0)
        {
            StepTabFocus((mods & LumosDesktopModifiers.Shift) != 0 ? -1 : 1);
            return;
        }

        if (_tabFocusActive && _tabFocusIdx >= 0 && _tabFocusIdx < _focusTargets.Count)
        {
            FocusTarget ft = _focusTargets[_tabFocusIdx];
            if (key is LumosDesktopKey.Enter or LumosDesktopKey.Space)
            {
                ActivateFocusedTarget(ft);
                return;
            }

            if ((key is LumosDesktopKey.Left or LumosDesktopKey.Right) && ft.Action is "vol_slider" or "brt_slider")
            {
                Int32 step = key == LumosDesktopKey.Right ? 5 : -5;
                if (ft.Action == "vol_slider")
                {
                    Int32 next = Math.Clamp(_rt.VolumePercent + step, 0, 100);
                    _rt.SetVolumeFromDesktop(next);
                    AnnounceAccessibility($"Volume {next} percent");
                }
                else
                {
                    Int32 next = Math.Clamp(_rt.BrightnessPercent + step, 5, 100);
                    _rt.SetBrightnessFromDesktop(next);
                    AnnounceAccessibility($"Phone brightness {next} percent");
                }

                _dirty = true;
                return;
            }
        }

        if (key == LumosDesktopKey.Escape)
        {
            if (_tabFocusActive) { _tabFocusActive = false; _dirty = true; return; }
            if (_startEditMode) { _startEditMode = false; AnnounceAccessibility("Exited Start tile editing"); _dirty = true; return; }
            if (_appContextItems is not null) { _appContextItems = null; _appContextTarget = null; _dirty = true; return; }
            if (_contextMenuAppId is not null) { _contextMenuAppId = null; _dirty = true; return; }
            if (_topDrawerOpen) { _topDrawerOpen = false; _dirty = true; return; }
            if (_bottomDrawerOpen) { _bottomDrawerOpen = false; _bottomHintVisible = false; _dirty = true; return; }
            if (_splitPickerPane >= 0) { _splitPickerPane = -1; _dirty = true; return; }
            if (_mode == DesktopViewMode.Start && !String.IsNullOrEmpty(_startSearchQuery))
            {
                _startSearchQuery = String.Empty;
                _dirty = true;
                return;
            }

            if (_mode == DesktopViewMode.AllApps)
            {
                _mode = DesktopViewMode.Start;
                _startSearchQuery = String.Empty;
                _dirty = true;
                return;
            }

            DesktopAppInstance? focused = GetFocusedApp();
            if (focused is not null && !focused.Host.OnHardwareBack())
            {
                _modeBeforeStart = _mode;
                _mode = DesktopViewMode.Start;
            }

            _dirty = true;
            return;
        }

        // Ctrl+C / Ctrl+X / Ctrl+V universal clipboard shortcuts
        if ((mods & LumosDesktopModifiers.Ctrl) != 0 && key is LumosDesktopKey.KeyC or LumosDesktopKey.KeyX or LumosDesktopKey.KeyV)
        {
            HandleClipboardShortcut(key);
            return;
        }

        // Start / All Apps keyboard search & navigation
        if (_mode is DesktopViewMode.Start or DesktopViewMode.AllApps)
        {
            if (key == LumosDesktopKey.Backspace && _startSearchQuery.Length > 0)
            {
                _startSearchQuery = _startSearchQuery[..^1];
                _dirty = true;
                return;
            }

            if (key == LumosDesktopKey.Enter && !String.IsNullOrWhiteSpace(_startSearchQuery))
            {
                InstalledAppDescriptor? match = FindFirstSearchAppMatch(_startSearchQuery);
                if (match is not null)
                {
                    _startSearchQuery = String.Empty;
                    OpenAppSingle(match.Id);
                }

                return;
            }

            if (key == LumosDesktopKey.Right && _mode == DesktopViewMode.Start)
            {
                _startScrollTargetX = Math.Clamp(_startScrollTargetX + _fb.Sc(240), 0f, _startMaxScrollX);
                _dirty = true;
                return;
            }

            if (key == LumosDesktopKey.Left && _mode == DesktopViewMode.Start)
            {
                _startScrollTargetX = Math.Clamp(_startScrollTargetX - _fb.Sc(240), 0f, _startMaxScrollX);
                _dirty = true;
                return;
            }

            if (key == LumosDesktopKey.Down && _mode == DesktopViewMode.Start)
            {
                _mode = DesktopViewMode.AllApps;
                _allAppsScrollY = 0;
                _dirty = true;
                return;
            }

            if (key == LumosDesktopKey.Up && _mode == DesktopViewMode.AllApps && _allAppsScrollY == 0)
            {
                _mode = DesktopViewMode.Start;
                _dirty = true;
                return;
            }

            return;
        }

        // Forward keyboard control keys to focused desktop app
        DesktopAppInstance? target = GetFocusedApp();
        if (target is null) return;

        switch (key)
        {
            case LumosDesktopKey.Backspace:
                target.Host.HandleAction(new HitBox(0, 0, 0, 0, LiteAction.KeyBackspace, 0), 0, 0);
                _dirty = true;
                break;
            case LumosDesktopKey.Enter:
                target.Host.HandleAction(new HitBox(0, 0, 0, 0, LiteAction.KeyEnter, 0), 0, 0);
                _dirty = true;
                break;
            case LumosDesktopKey.Space:
                target.Host.HandleAction(new HitBox(0, 0, 0, 0, LiteAction.KeyChar, ' '), 0, 0);
                _dirty = true;
                break;
            case LumosDesktopKey.Up:
                target.Host.OnVerticalScroll(_fb.Sc(64));
                _dirty = true;
                break;
            case LumosDesktopKey.Down:
                target.Host.OnVerticalScroll(-_fb.Sc(64));
                _dirty = true;
                break;
            case LumosDesktopKey.PageUp:
                target.Host.OnVerticalScroll(_fb.Sc(320));
                _dirty = true;
                break;
            case LumosDesktopKey.PageDown:
                target.Host.OnVerticalScroll(-_fb.Sc(320));
                _dirty = true;
                break;
        }
    }

    private void HandleClipboardShortcut(LumosDesktopKey key)
    {
        if (_mode is DesktopViewMode.Start or DesktopViewMode.AllApps)
        {
            if (key == LumosDesktopKey.KeyC && !String.IsNullOrEmpty(_startSearchQuery))
            {
                LumosClipboardStore.SetText(_startSearchQuery);
            }
            else if (key == LumosDesktopKey.KeyX && !String.IsNullOrEmpty(_startSearchQuery))
            {
                LumosClipboardStore.SetText(_startSearchQuery);
                _startSearchQuery = String.Empty;
                _dirty = true;
            }
            else if (key == LumosDesktopKey.KeyV)
            {
                LumosClipboardData clip = LumosClipboardStore.Current;
                if (clip.Kind == LumosClipboardKind.Text && !String.IsNullOrEmpty(clip.Text))
                {
                    String clean = clip.Text.Replace("\r", String.Empty).Replace("\n", " ");
                    Int32 space = Math.Max(0, 32 - _startSearchQuery.Length);
                    if (space > 0)
                    {
                        _startSearchQuery += clean.Length > space ? clean[..space] : clean;
                        _dirty = true;
                    }
                }
            }

            return;
        }

        DesktopAppInstance? focused = GetFocusedApp();
        if (focused is null) return;

        if (key == LumosDesktopKey.KeyC)
        {
            if (focused.Host.TryCopySelection()) _dirty = true;
        }
        else if (key == LumosDesktopKey.KeyX)
        {
            if (focused.Host.TryCutSelection()) _dirty = true;
        }
        else if (key == LumosDesktopKey.KeyV)
        {
            if (focused.Host.TryPasteClipboard())
            {
                _dirty = true;
                return;
            }

            // Universal text paste fallback into ANY LUMOS app supporting LiteAction.KeyChar
            LumosClipboardData clip = LumosClipboardStore.Current;
            if (clip.Kind == LumosClipboardKind.Text && !String.IsNullOrEmpty(clip.Text))
            {
                Int32 maxChars = Math.Min(clip.Text.Length, 2048);
                for (Int32 i = 0; i < maxChars; i++)
                {
                    Char ch = clip.Text[i];
                    if (ch == '\r') continue;
                    if (ch == '\n')
                    {
                        focused.Host.HandleAction(new HitBox(0, 0, 0, 0, LiteAction.KeyEnter, 0), 0, 0);
                    }
                    else if (ch >= 0x20 && ch != 0x7F)
                    {
                        focused.Host.HandleAction(new HitBox(0, 0, 0, 0, LiteAction.KeyChar, ch), 0, 0);
                    }
                }

                _dirty = true;
            }
        }
    }

    private void TryCopyStartTileImage(String appId)
    {
        String? path = null;
        if (appId.Equals("photos", StringComparison.OrdinalIgnoreCase))
        {
            path = "/opt/lumos/images/magazine_photos_tile.png";
        }
        else if (appId.Equals("calendar", StringComparison.OrdinalIgnoreCase))
        {
            path = "/opt/lumos/images/magazine_hero.png";
        }

        if (path is not null && File.Exists(path))
        {
            try
            {
                Byte[] bytes = File.ReadAllBytes(path);
                if (bytes.Length >= 8)
                {
                    LumosClipboardStore.SetImagePng(bytes, path);
                }
            }
            catch { }
        }
    }

    private void HandleTextChar(Char ch)
    {
        if (ch < 32 || ch == 127) return;

        if (_rt.IsLockedForDesktop)
        {
            if (!_desktopPinPromptOpen)
            {
                if (_rt.IsPinRequiredForDesktop)
                {
                    _desktopPinPromptOpen = true;
                    _desktopPinBuffer = String.Empty;
                    _desktopPinError = String.Empty;
                }
                else
                {
                    _rt.UnlockFromDesktop();
                    _dirty = true;
                    return;
                }
            }

            if (ch >= '0' && ch <= '9' && _desktopPinBuffer.Length < LumosPasscodeStore.MaxPinLength)
            {
                (_, Int64 remSec) = LumosPinAttemptTracker.GetStatus();
                if (remSec <= 0)
                {
                    _desktopPinBuffer += ch;
                    _desktopPinError = String.Empty;
                }

                _dirty = true;
            }

            return;
        }

        if (_topDrawerOpen || _bottomDrawerOpen) return;

        if (_mode is DesktopViewMode.Start or DesktopViewMode.AllApps)
        {
            if (_startSearchQuery.Length < 32)
            {
                _startSearchQuery += ch;
                _dirty = true;
            }

            return;
        }

        DesktopAppInstance? target = GetFocusedApp();
        if (target is not null)
        {
            target.Host.HandleAction(new HitBox(0, 0, 0, 0, LiteAction.KeyChar, ch), 0, 0);
            _dirty = true;
        }
    }

    private Boolean DispatchDesktopHitAt(Int32 x, Int32 y)
    {
        for (Int32 i = _hits.Count - 1; i >= 0; i--)
        {
            DesktopHit h = _hits[i];
            if (x >= h.X && x <= h.X + h.W && y >= h.Y && y <= h.Y + h.H)
            {
                ExecuteDesktopAction(h);
                return true;
            }
        }

        return false;
    }

    private void ExecuteDesktopAction(in DesktopHit h)
    {
        switch (h.Action)
        {
            case "pin_digit":
                if (!String.IsNullOrEmpty(h.Arg))
                {
                    (_, Int64 rem) = LumosPinAttemptTracker.GetStatus();
                    if (rem <= 0 && _desktopPinBuffer.Length < LumosPasscodeStore.MaxPinLength)
                    {
                        _desktopPinBuffer += h.Arg;
                        _desktopPinError = String.Empty;
                    }
                }

                break;

            case "pin_back":
                if (_desktopPinBuffer.Length > 0) _desktopPinBuffer = _desktopPinBuffer[..^1];
                break;

            case "pin_ok":
                SubmitDesktopPin();
                break;

            case "pin_cancel":
                _desktopPinPromptOpen = false;
                _desktopPinBuffer = String.Empty;
                _desktopPinError = String.Empty;
                break;

            case "toggle_top_drawer":
                _topDrawerOpen = !_topDrawerOpen;
                if (_topDrawerOpen)
                {
                    _topDrawerLeftScrollY = 0;
                    _topDrawerRightScrollY = 0;
                    _bottomDrawerOpen = false;
                    _bottomHintVisible = false;
                    _contextMenuAppId = null;
                }

                break;

            case "dismiss_top_drawer":
                _topDrawerOpen = false;
                break;

            case "top_drawer_noop":
                break;

            case "open_bottom_drawer":
                _bottomDrawerOpen = true;
                _bottomDrawerScrollX = 0;
                _topDrawerOpen = false;
                _contextMenuAppId = null;
                CaptureOpenAppThumbnails();
                break;

            case "dismiss_bottom_drawer":
                _bottomDrawerOpen = false;
                _bottomHintVisible = false;
                break;

            case "bottom_drawer_noop":
                break;

            case "dismiss_split_picker":
                _splitPickerPane = -1;
                break;

            case "split_picker_noop":
                break;

            case "goto_start":
                _modeBeforeStart = _mode;
                _mode = DesktopViewMode.Start;
                _topDrawerOpen = false;
                _bottomDrawerOpen = false;
                _bottomHintVisible = false;
                _contextMenuAppId = null;
                _startSearchQuery = String.Empty;
                break;

            case "goto_allapps":
                _mode = DesktopViewMode.AllApps;
                _allAppsScrollY = 0;
                _topDrawerOpen = false;
                _bottomDrawerOpen = false;
                _contextMenuAppId = null;
                break;

            case "clear_search":
                _startSearchQuery = String.Empty;
                break;

            case "launch_app":
                if (!String.IsNullOrEmpty(h.Arg)) OpenAppSingle(h.Arg);
                break;

            case "switch_app":
                if (!String.IsNullOrEmpty(h.Arg)) OpenAppSingle(h.Arg);
                break;

            case "close_app":
                if (!String.IsNullOrEmpty(h.Arg)) CloseOpenApp(h.Arg);
                break;

            case "close_all_apps":
                CloseAllOpenApps();
                break;

            case "pair_split":
                if (!String.IsNullOrEmpty(h.Arg))
                {
                    String other = _activeAppId is not null && !_activeAppId.Equals(h.Arg, StringComparison.OrdinalIgnoreCase)
                        ? _activeAppId
                        : FindBestDefaultRightApp(h.Arg);
                    EnterSplitMultitask(other, h.Arg);
                }

                break;

            case "toggle_split":
                ToggleMultitaskSplitView();
                break;

            case "split_swap":
                (_splitLeftAppId, _splitRightAppId) = (_splitRightAppId, _splitLeftAppId);
                _splitFocusedPane = _splitFocusedPane == 0 ? 1 : 0;
                break;

            case "split_expand":
                OpenAppSingle(h.Param == 0 ? _splitLeftAppId : _splitRightAppId);
                break;

            case "split_open_picker":
                _splitPickerPane = Math.Clamp(h.Param, 0, 1);
                _splitPickerScrollPx = 0;
                break;

            case "split_pick_app":
                if (_splitPickerPane >= 0 && !String.IsNullOrEmpty(h.Arg))
                {
                    String chosen = h.Arg.ToLowerInvariant();
                    if (_splitPickerPane == 0)
                    {
                        if (chosen.Equals(_splitRightAppId, StringComparison.OrdinalIgnoreCase))
                        {
                            (_splitLeftAppId, _splitRightAppId) = (_splitRightAppId, _splitLeftAppId);
                        }
                        else
                        {
                            _splitLeftAppId = chosen;
                            _ = EnsureAppInstance(chosen);
                        }

                        _splitFocusedPane = 0;
                    }
                    else
                    {
                        if (chosen.Equals(_splitLeftAppId, StringComparison.OrdinalIgnoreCase))
                        {
                            (_splitLeftAppId, _splitRightAppId) = (_splitRightAppId, _splitLeftAppId);
                        }
                        else
                        {
                            _splitRightAppId = chosen;
                            _ = EnsureAppInstance(chosen);
                        }

                        _splitFocusedPane = 1;
                    }

                    _splitPickerPane = -1;
                }

                break;

            case "ctx_open":
                if (!String.IsNullOrEmpty(h.Arg)) OpenAppSingle(h.Arg);
                break;

            case "ctx_split":
                if (!String.IsNullOrEmpty(h.Arg)) EnterSplitMultitask(h.Arg, null);
                break;

            case "ctx_resize":
                if (!String.IsNullOrEmpty(h.Arg)) _rt.StartLayout.TryCycleResize(h.Arg, out _);
                _contextMenuAppId = null;
                break;

            case "ctx_pin_toggle":
                if (!String.IsNullOrEmpty(h.Arg))
                {
                    if (_rt.StartLayout.IsPinned(h.Arg)) _rt.StartLayout.UnpinApp(h.Arg);
                    else _rt.StartLayout.TryPinApp(h.Arg, out _);
                }

                _contextMenuAppId = null;
                break;

            case "ctx_copy_image":
                if (!String.IsNullOrEmpty(h.Arg))
                {
                    TryCopyStartTileImage(h.Arg);
                }

                _contextMenuAppId = null;
                break;

            case "app_ctx_item":
                if (_appContextTarget is not null && !String.IsNullOrEmpty(h.Arg))
                {
                    DesktopAppInstance target = _appContextTarget;
                    Int32 lx = _appContextLocalX;
                    Int32 ly = _appContextLocalY;
                    _appContextItems = null;
                    _appContextTarget = null;
                    target.Host.HandleContextMenuAction(h.Arg, lx, ly);
                }
                else
                {
                    _appContextItems = null;
                    _appContextTarget = null;
                }

                break;

            case "start_scroll_left":
                _startScrollTargetX = Math.Clamp(_startScrollTargetX - _fb.Sc(360), 0f, _startMaxScrollX);
                break;

            case "start_scroll_right":
                _startScrollTargetX = Math.Clamp(_startScrollTargetX + _fb.Sc(360), 0f, _startMaxScrollX);
                break;

            case "exit_edit_mode":
                _startEditMode = false;
                AnnounceAccessibility("Done editing Start tiles");
                break;

            case "edit_unpin":
                if (!String.IsNullOrEmpty(h.Arg))
                {
                    _rt.StartLayout.UnpinApp(h.Arg);
                    ShowDesktopToast($"Unpinned {ResolveAppName(h.Arg)}");
                    AnnounceAccessibility($"Unpinned {ResolveAppName(h.Arg)}");
                }

                break;

            case "edit_resize":
                if (!String.IsNullOrEmpty(h.Arg) && _rt.StartLayout.TryCycleResize(h.Arg, out StartTileSize nextSz))
                {
                    AnnounceAccessibility($"{ResolveAppName(h.Arg)} resized to {nextSz}");
                }

                break;

            case "edit_tile_menu":
                if (!String.IsNullOrEmpty(h.Arg))
                {
                    _contextMenuAppId = h.Arg;
                    _contextMenuIsPinned = _rt.StartLayout.IsPinned(h.Arg);
                    _contextMenuX = Math.Clamp(h.X, _fb.Sc(12), Math.Max(_fb.Sc(12), _fb.Width - _fb.Sc(230)));
                    _contextMenuY = Math.Clamp(h.Y + h.H + _fb.Sc(4), DesktopStatusBarH + _fb.Sc(8), Math.Max(DesktopStatusBarH + _fb.Sc(8), _fb.Height - _fb.Sc(240)));
                }

                break;

            case "qa_dynamic":
                if (!String.IsNullOrEmpty(h.Arg))
                {
                    _rt.ExecuteQuickActionFromDesktop(h.Arg, out String? launchApp);
                    if (!String.IsNullOrEmpty(launchApp))
                    {
                        _topDrawerOpen = false;
                        OpenAppSingle(launchApp);
                    }
                }

                break;

            case "qa_customize":
                _topDrawerOpen = false;
                OpenAppSingle("settings:quickactions");
                break;

            case "qa_wifi":
                _rt.SetWifiEnabled(!_rt.WifiOn);
                break;

            case "qa_bt":
                _rt.ToggleBluetoothFromDesktop();
                break;

            case "qa_location":
                _rt.ToggleLocationFromDesktop();
                ShowDesktopToast(_rt.IsLocationEnabledForDesktop ? "Location enabled" : "Location disabled");
                break;

            case "qa_saver":
                _rt.SetBatterySaverEnabled(!_rt.BatterySaverEnabled);
                break;

            case "qa_theme":
                _rt.SetDarkModeFromDesktop(!_rt.IsDark);
                break;

            case "qa_settings":
                _topDrawerOpen = false;
                OpenAppSingle("settings");
                break;

            case "qa_lock":
                _topDrawerOpen = false;
                _bottomDrawerOpen = false;
                _desktopPinPromptOpen = false;
                _rt.LockFromDesktop();
                break;

            case "qa_poweroff":
                _topDrawerOpen = false;
                _rt.PowerOffFromDesktop();
                break;

            case "tl_dismiss":
                if (!String.IsNullOrEmpty(h.Arg))
                {
                    LumosTimelineStore.RemoveEvent(h.Arg);
                    _rt.RefreshTimelineFromDesktop();
                }

                break;

            case "tl_clear":
                LumosTimelineStore.ClearAll();
                _rt.RefreshTimelineFromDesktop();
                break;
        }

        _dirty = true;
    }

    private void SubmitDesktopPin()
    {
        (_, Int64 cooldownSec) = LumosPinAttemptTracker.GetStatus();
        if (cooldownSec > 0)
        {
            _desktopPinBuffer = String.Empty;
            _dirty = true;
            return;
        }

        if (_desktopPinBuffer.Length == 0) return;

        if (LumosPasscodeStore.VerifyPin(_desktopPinBuffer))
        {
            _desktopPinBuffer = String.Empty;
            _desktopPinError = String.Empty;
            _desktopPinPromptOpen = false;
            _rt.UnlockFromDesktop();
        }
        else
        {
            (_, Int64 waitSec) = LumosPinAttemptTracker.RecordWrongAttempt();
            _desktopPinBuffer = String.Empty;
            _desktopPinError = waitSec > 0
                ? $"Try again in {LumosLockPolicy.FormatWaitDuration(waitSec)}"
                : "Incorrect pin";
        }

        _dirty = true;
    }

    private void OpenAppSingle(String appId)
    {
        String norm = NormalizeDesktopAppId(appId, fallback: "notes");
        DesktopAppInstance inst = EnsureAppInstance(norm);
        inst.LastUsedMs = Environment.TickCount64;
        _activeAppId = norm;
        _mode = DesktopViewMode.SingleApp;
        _modeBeforeStart = DesktopViewMode.SingleApp;
        _topDrawerOpen = false;
        _bottomDrawerOpen = false;
        _bottomHintVisible = false;
        _contextMenuAppId = null;
        _splitPickerPane = -1;
        _dirty = true;
    }

    private DesktopAppInstance EnsureAppInstance(String appId)
    {
        String norm = appId.Trim().ToLowerInvariant();
        DesktopAppInstance? existing = FindAppInstance(norm);
        if (existing is not null)
        {
            existing.LastUsedMs = Environment.TickCount64;
            return existing;
        }

        // Keep desktop memory lean on constrained hardware
        Int32 maxApps = (_rt.TotalRamMb > 0 && _rt.TotalRamMb <= 800) ? 4 : 8;
        while (_openApps.Count >= maxApps)
        {
            Int32 evictIdx = -1;
            Int64 oldest = Int64.MaxValue;
            for (Int32 i = 0; i < _openApps.Count; i++)
            {
                String id = _openApps[i].AppId;
                if (id.Equals(_activeAppId, StringComparison.OrdinalIgnoreCase) ||
                    (_mode == DesktopViewMode.SplitMultitask &&
                     (id.Equals(_splitLeftAppId, StringComparison.OrdinalIgnoreCase) ||
                      id.Equals(_splitRightAppId, StringComparison.OrdinalIgnoreCase))))
                {
                    continue;
                }

                if (_openApps[i].LastUsedMs < oldest)
                {
                    oldest = _openApps[i].LastUsedMs;
                    evictIdx = i;
                }
            }

            if (evictIdx < 0) break;
            _openApps[evictIdx].Dispose();
            _openApps.RemoveAt(evictIdx);
        }

        DesktopAppInstance created = new(norm, _rt);
        _openApps.Add(created);
        return created;
    }

    private DesktopAppInstance? FindAppInstance(String? appId)
    {
        if (String.IsNullOrEmpty(appId)) return null;
        for (Int32 i = 0; i < _openApps.Count; i++)
        {
            if (_openApps[i].AppId.Equals(appId, StringComparison.OrdinalIgnoreCase))
            {
                return _openApps[i];
            }
        }

        return null;
    }

    private DesktopAppInstance? GetFocusedApp()
    {
        if (_mode == DesktopViewMode.SingleApp) return FindAppInstance(_activeAppId);
        if (_mode == DesktopViewMode.SplitMultitask) return FindAppInstance(_splitFocusedPane == 0 ? _splitLeftAppId : _splitRightAppId);
        return null;
    }

    private void CloseOpenApp(String appId)
    {
        Int32 idx = _openApps.FindIndex(a => a.AppId.Equals(appId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return;

        _openApps[idx].Dispose();
        _openApps.RemoveAt(idx);

        if (_mode == DesktopViewMode.SingleApp && String.Equals(_activeAppId, appId, StringComparison.OrdinalIgnoreCase))
        {
            if (_openApps.Count > 0)
            {
                _activeAppId = _openApps[^1].AppId;
            }
            else
            {
                _activeAppId = null;
                _mode = DesktopViewMode.Start;
            }
        }
        else if (_mode == DesktopViewMode.SplitMultitask &&
                 (appId.Equals(_splitLeftAppId, StringComparison.OrdinalIgnoreCase) ||
                  appId.Equals(_splitRightAppId, StringComparison.OrdinalIgnoreCase)))
        {
            String survivor = appId.Equals(_splitLeftAppId, StringComparison.OrdinalIgnoreCase) ? _splitRightAppId : _splitLeftAppId;
            if (FindAppInstance(survivor) is not null)
            {
                OpenAppSingle(survivor);
            }
            else
            {
                _activeAppId = null;
                _mode = DesktopViewMode.Start;
            }
        }
    }

    private void CloseAllOpenApps()
    {
        for (Int32 i = 0; i < _openApps.Count; i++) _openApps[i].Dispose();
        _openApps.Clear();
        _activeAppId = null;
        _mode = DesktopViewMode.Start;
        _modeBeforeStart = DesktopViewMode.Start;
        _bottomDrawerOpen = false;
        _bottomHintVisible = false;
    }

    private void CaptureOpenAppThumbnails()
    {
        Int32 tw = _fb.Sc(196);
        Int32 th = _fb.Sc(110);
        for (Int32 i = 0; i < _openApps.Count; i++)
        {
            _openApps[i].CaptureThumbnail(tw, th);
        }
    }

    private String FindBestDefaultLeftApp()
    {
        if (_activeAppId is not null) return _activeAppId;
        if (_openApps.Count > 0) return _openApps[^1].AppId;
        return "browser";
    }

    private String FindBestDefaultRightApp(String left)
    {
        for (Int32 i = _openApps.Count - 1; i >= 0; i--)
        {
            if (!_openApps[i].AppId.Equals(left, StringComparison.OrdinalIgnoreCase))
            {
                return _openApps[i].AppId;
            }
        }

        return left.Equals("notes", StringComparison.OrdinalIgnoreCase) ? "calculator" : "notes";
    }

    private static String NormalizeDesktopAppId(String? raw, String fallback)
    {
        if (String.IsNullOrWhiteSpace(raw)) return fallback;
        String id = raw.Trim().ToLowerInvariant();
        if (id == "camera") return fallback;
        return id;
    }

    private InstalledAppDescriptor? FindFirstSearchAppMatch(String query)
    {
        IReadOnlyList<InstalledAppDescriptor> apps = _rt.InstalledApps;
        for (Int32 i = 0; i < apps.Count; i++)
        {
            if (apps[i].Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                apps[i].Id.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                return apps[i];
            }
        }

        return null;
    }

    // =========================================================================
    // RENDERING (Lock Screen, Windows 8 Mosaic Start, All Apps, Apps, Split, Hot-Edges)
    // =========================================================================
    private void RenderDesktopFrame()
    {
        _hits.Clear();
        _startCards.Clear();
        _fb.ResetTransformAndClip();

        LiteTheme th = LiteUiPrimitives.ResolveTheme(_rt.IsDark, _rt.AccentIdx);

        if (_rt.IsLockedForDesktop)
        {
            RenderDesktopLockScreen(th);
            return;
        }

        Int32 barH = DesktopStatusBarH;
        _fb.FillRect(0, 0, _fb.Width, _fb.Height, th.Bg);

        switch (_mode)
        {
            case DesktopViewMode.Start:
                if (LumosPresentationRegistry.Current.IsAuraDesktop)
                {
                    RenderAuraDesktopStartScreen(th, barH);
                }
                else
                {
                    RenderWindows8StartScreen(th, barH);
                }

                break;
            case DesktopViewMode.AllApps:
                RenderDesktopAllApps(th, barH);
                break;
            case DesktopViewMode.SingleApp:
                RenderSingleDesktopApp(th, barH);
                break;
            case DesktopViewMode.SplitMultitask:
                RenderSplitMultitaskView(th, barH);
                break;
        }

        // Always-visible top bar (in Aura desktop, bottom dock also renders on Start/AllApps)
        if (LumosPresentationRegistry.Current.IsAuraDesktop)
        {
            RenderAuraDesktopTopBar(th, barH);
        }
        else
        {
            RenderDesktopTopStatusBar(th, barH);
        }

        if (_topDrawerAnim > 0.005f)
        {
            RenderExpandedActionCenter(th, barH);
        }

        // Bottom hot-edge expander & Open Apps Switcher (NO taskbar!)
        if (_bottomDrawerAnim > 0.005f)
        {
            RenderBottomOpenAppsDrawer(th);
        }
        else if (_bottomHintVisible)
        {
            RenderBottomEdgeExpanderHint(th);
        }

        // Right-click context menus (Start tiles or hosted apps)
        if (_appContextItems is { Count: > 0 })
        {
            RenderAppContextMenu(th);
        }
        else if (_contextMenuAppId is not null)
        {
            RenderDesktopContextMenu(th);
        }

        // Subtle desktop toast banner (honors LUMUI Presentation ToastStyle: top_banner / floating / bottom_pill)
        if (!String.IsNullOrEmpty(_desktopToastText) && Environment.TickCount64 < _desktopToastExpireMs)
        {
            LumosResolvedPresentation presToast = LumosPresentationRegistry.Current;
            String locToast = LumuiLocale.T(_desktopToastText);
            Int32 tw = _fb.MeasureText(locToast, _fb.Sc(12.5f), 1) + _fb.Sc(28);
            Int32 th2 = _fb.Sc(34);
            Int32 tx = presToast.BottomPillToasts
                ? ((_fb.Width - tw) / 2)
                : (presToast.FloatingToasts ? (_fb.Width - tw - _fb.Sc(20)) : (_fb.Width - tw - _fb.Sc(16)));
            Int32 ty = presToast.BottomPillToasts
                ? (_fb.Height - th2 - _fb.Sc(24))
                : (barH + _fb.Sc(10));
            _fb.FillRect(tx, ty, tw, th2, th.IsDark ? FramebufferCanvas.Hex(0x1E2430) : FramebufferCanvas.Hex(0xFFFFFF));
            _fb.FillRect(tx, ty, _fb.Sc(3), th2, th.Accent);
            _fb.StrokeRect(tx, ty, tw, th2, 1, th.Hairline);
            _fb.DrawText(tx + _fb.Sc(14), ty + _fb.Sc(22), locToast, _fb.Sc(12.5f), 1, th.Ink, tw - _fb.Sc(20));
        }

        // Rebuild keyboard Tab focus order & draw crisp high-contrast accessibility focus ring
        RebuildFocusTargets();
        if (_tabFocusActive && _tabFocusIdx >= 0 && _tabFocusIdx < _focusTargets.Count)
        {
            FocusTarget ft = _focusTargets[_tabFocusIdx];
            _fb.StrokeRect(ft.X - 2, ft.Y - 2, ft.W + 4, ft.H + 4, 2, FramebufferCanvas.Hex(0xFFFFFF));
            _fb.StrokeRect(ft.X, ft.Y, ft.W, ft.H, 2, th.Accent);
        }
    }

    private void AnnounceAccessibility(String text)
    {
        ActiveOutput?.SendAccessibility(text);
    }

    private void StepTabFocus(Int32 direction)
    {
        RebuildFocusTargets();
        if (_focusTargets.Count == 0)
        {
            _tabFocusActive = false;
            return;
        }

        if (!_tabFocusActive || _tabFocusIdx < 0 || _tabFocusIdx >= _focusTargets.Count)
        {
            _tabFocusIdx = direction >= 0 ? 0 : _focusTargets.Count - 1;
        }
        else
        {
            _tabFocusIdx = (_tabFocusIdx + direction + _focusTargets.Count) % _focusTargets.Count;
        }

        _tabFocusActive = true;
        FocusTarget cur = _focusTargets[_tabFocusIdx];
        AnnounceAccessibility($"{cur.Label}, {cur.Role}, {_tabFocusIdx + 1} of {_focusTargets.Count}");
        _dirty = true;
    }

    private void ActivateFocusedTarget(FocusTarget ft)
    {
        Int32 cx = ft.X + (ft.W / 2);
        Int32 cy = ft.Y + (ft.H / 2);
        if (ft.Action == "__app_hit")
        {
            if (_mode == DesktopViewMode.SingleApp && _activeAppId is not null)
            {
                DispatchAppClick(FindAppInstance(_activeAppId), cx, cy - DesktopStatusBarH);
            }
            else if (_mode == DesktopViewMode.SplitMultitask)
            {
                if (cx < _splitDivX) DispatchAppClick(FindAppInstance(_splitLeftAppId), cx - _splitLeftViewX, cy - _splitLeftViewY);
                else DispatchAppClick(FindAppInstance(_splitRightAppId), cx - _splitRightViewX, cy - _splitRightViewY);
            }

            AnnounceAccessibility($"Activated {ft.Label}");
            _dirty = true;
            return;
        }

        DispatchDesktopHitAt(cx, cy);
        AnnounceAccessibility($"Activated {ft.Label}");
    }

    private void RebuildFocusTargets()
    {
        _focusTargets.Clear();
        for (Int32 i = 0; i < _hits.Count; i++)
        {
            DesktopHit h = _hits[i];
            if (h.W <= 0 || h.H <= 0) continue;
            (String label, String role) = DescribeDesktopHit(h);
            _focusTargets.Add(new FocusTarget(h.X, h.Y, h.W, h.H, label, role, h.Action, h.Arg));
        }

        if (!_rt.IsLockedForDesktop && !_topDrawerOpen && !_bottomDrawerOpen && _appContextItems is null && _contextMenuAppId is null && _splitPickerPane < 0)
        {
            if (_mode == DesktopViewMode.SingleApp && _activeAppId is not null)
            {
                AddHostedAppFocusTargets(FindAppInstance(_activeAppId), 0, DesktopStatusBarH);
            }
            else if (_mode == DesktopViewMode.SplitMultitask)
            {
                AddHostedAppFocusTargets(FindAppInstance(_splitLeftAppId), _splitLeftViewX, _splitLeftViewY);
                AddHostedAppFocusTargets(FindAppInstance(_splitRightAppId), _splitRightViewX, _splitRightViewY);
            }
        }

        if (_tabFocusIdx >= _focusTargets.Count)
        {
            _tabFocusIdx = _focusTargets.Count - 1;
        }
    }

    private void AddHostedAppFocusTargets(DesktopAppInstance? inst, Int32 ox, Int32 oy)
    {
        if (inst is null) return;
        for (Int32 i = 0; i < inst.Hits.Count; i++)
        {
            HitBox hb = inst.Hits[i];
            if (hb.W <= 0 || hb.H <= 0) continue;
            String lbl = !String.IsNullOrWhiteSpace(hb.StrParam) ? hb.StrParam : hb.Action.ToString();
            _focusTargets.Add(new FocusTarget(ox + hb.X, oy + hb.Y, hb.W, hb.H, lbl, "control", "__app_hit"));
        }
    }

    private (String Label, String Role) DescribeDesktopHit(DesktopHit h) => h.Action switch
    {
        "goto_start" => ("Start", "button"),
        "goto_allapps" => ("Apps list", "button"),
        "toggle_top_drawer" => ("Action center", "button"),
        "toggle_split" => (_mode == DesktopViewMode.SplitMultitask ? "Exit side by side" : "Side by side", "button"),
        "qa_wifi" => ($"Wi-Fi {(_rt.WifiOn ? "on" : "off")}", "toggle button"),
        "qa_bt" => ($"Bluetooth {(_rt.IsBluetoothEnabledForDesktop ? "on" : "off")}", "toggle button"),
        "qa_location" => ($"Location {(_rt.IsLocationEnabledForDesktop ? "on" : "off")}", "toggle button"),
        "qa_saver" => ($"Battery saver {(_rt.BatterySaverEnabled ? "on" : "off")}", "toggle button"),
        "qa_theme" => (_rt.IsDark ? "Dark theme" : "Light theme", "toggle button"),
        "qa_settings" => ("Settings", "button"),
        "qa_lock" => ("Lock device", "button"),
        "qa_poweroff" => ("Power off", "button"),
        "vol_slider" => ($"Volume {_rt.VolumePercent} percent", "slider"),
        "brt_slider" => ($"Phone brightness {_rt.BrightnessPercent} percent", "slider"),
        "launch_app" => ($"{ResolveAppName(h.Arg ?? String.Empty)} tile", "button"),
        "switch_app" => ($"Switch to {ResolveAppName(h.Arg ?? String.Empty)}", "button"),
        "close_app" => ($"Close {ResolveAppName(h.Arg ?? String.Empty)}", "button"),
        "pair_split" => ($"Open {ResolveAppName(h.Arg ?? String.Empty)} side by side", "button"),
        "close_all_apps" => ("Close all open apps", "button"),
        "edit_unpin" => ($"Unpin {ResolveAppName(h.Arg ?? String.Empty)}", "button"),
        "edit_resize" => ($"Resize {ResolveAppName(h.Arg ?? String.Empty)} tile", "button"),
        "edit_tile_menu" => ($"{ResolveAppName(h.Arg ?? String.Empty)} tile options", "button"),
        "exit_edit_mode" => ("Done editing Start", "button"),
        "start_scroll_left" => ("Scroll Start left", "button"),
        "start_scroll_right" => ("Scroll Start right", "button"),
        "pin_digit" => ($"Digit {h.Arg}", "button"),
        "pin_ok" => ("Confirm pin", "button"),
        "pin_back" => ("Backspace", "button"),
        _ => (!String.IsNullOrWhiteSpace(h.Arg) ? h.Arg : h.Action, "button")
    };

    // -------------------------------------------------------------------------
    // 1. DESKTOP LOCK SCREEN & PIN ENTRY
    // -------------------------------------------------------------------------
    private void RenderDesktopLockScreen(LiteTheme th)
    {
        Int32 w = _fb.Width;
        Int32 h = _fb.Height;
        UInt32 white = FramebufferCanvas.Hex(0xFFFFFF);

        _fb.FillRect(0, 0, w, h, FramebufferCanvas.Hex(0x0B0D14));
        RgbaImage? wall = _rt.DesktopLockWallpaper;
        if (wall is not null)
        {
            _fb.BlitScaledFill(wall, 0, 0, w, h);
        }
        else
        {
            _fb.FillVGradAlpha(0, 0, w, h, FramebufferCanvas.Rgba(18, 28, 48, 255), FramebufferCanvas.Rgba(10, 12, 18, 255));
        }

        _fb.FillVGradAlpha(0, h / 2, w, h - (h / 2), FramebufferCanvas.Rgba(0, 0, 0, 0), FramebufferCanvas.Rgba(0, 0, 0, 175));

        DateTime now = LumosClockSettings.GetLocalNow();
        if (!_desktopPinPromptOpen)
        {
            LumosResolvedPresentation pres = LumosPresentationRegistry.Current;
            String timeStr = LumosClockSettings.FormatTime(now);
            String dateStr = LumosClockSettings.FormatDate(now);
            Int32 padL = _fb.Sc(48);
            Int32 timePx = pres.MinimalLockClock ? _fb.Sc(68) : _fb.Sc(88);
            Int32 datePx = pres.MinimalLockClock ? _fb.Sc(20) : _fb.Sc(24);
            if (pres.CenteredLockClock)
            {
                Int32 tw = _fb.MeasureText(timeStr, timePx, 6);
                Int32 dw = _fb.MeasureText(dateStr, datePx, 0);
                _fb.DrawText((w - tw) / 2, (h / 2) - _fb.Sc(12), timeStr, timePx, 6, white, w - (padL * 2));
                _fb.DrawText((w - dw) / 2, (h / 2) + _fb.Sc(28), dateStr, datePx, 0, FramebufferCanvas.Rgba(255, 255, 255, 225), w - (padL * 2));
            }
            else
            {
                _fb.DrawText(padL, h - _fb.Sc(100), timeStr, timePx, 6, white, w - (padL * 2));
                _fb.DrawText(padL + _fb.Sc(4), h - _fb.Sc(60), dateStr, datePx, 0, FramebufferCanvas.Rgba(255, 255, 255, 225), w - (padL * 2));
            }

            String hint = LumuiLocale.T(_rt.IsPinRequiredForDesktop ? "Click or press any key to enter pin" : "Click or press any key to unlock");
            Int32 hintSz = _fb.Sc(15);
            Int32 hw = _fb.MeasureText(hint, hintSz, 0);
            Int32 hintX = pres.CenteredLockClock ? ((w - hw) / 2) : (w - padL - hw);
            _fb.DrawText(hintX, h - _fb.Sc(62), hint, hintSz, 0, FramebufferCanvas.Rgba(255, 255, 255, 200), hw + 12);
            return;
        }

        // Centered solid dark Desktop PIN panel (consistent Sentence case "Enter pin", zero length disclosure)
        _fb.FillRect(0, 0, w, h, FramebufferCanvas.Rgba(8, 10, 16, 155));

        Int32 panelW = _fb.Sc(340);
        Int32 keyGap = _fb.Sc(8);
        Int32 keyW = (panelW - _fb.Sc(40) - (keyGap * 2)) / 3;
        Int32 keyH = _fb.Sc(52);
        Int32 panelH = _fb.Sc(108) + (4 * keyH) + (3 * keyGap) + _fb.Sc(24);
        Int32 px = (w - panelW) / 2;
        Int32 py = (h - panelH) / 2;

        _fb.FillRect(px, py, panelW, panelH, FramebufferCanvas.Hex(0x1E2025));
        _fb.StrokeRect(px, py, panelW, panelH, 1, FramebufferCanvas.Rgba(255, 255, 255, 36));

        (_, Int64 cooldownSec) = LumosPinAttemptTracker.GetStatus();
        Boolean inCooldown = cooldownSec > 0;
        Int32 promptCy = py + _fb.Sc(52);
        UInt32 errCol = FramebufferCanvas.Hex(0xF26C63);

        if (inCooldown)
        {
            String msg = LumuiLocale.T($"Try again in {LumosLockPolicy.FormatWaitDuration(cooldownSec)}");
            Int32 mw = _fb.MeasureText(msg, _fb.Sc(16), 1);
            _fb.DrawText(px + ((panelW - mw) / 2), promptCy, msg, _fb.Sc(16), 1, errCol, panelW - _fb.Sc(24));
        }
        else if (_desktopPinBuffer.Length > 0)
        {
            Int32 cnt = _desktopPinBuffer.Length;
            Int32 dotR = cnt > 10 ? _fb.Sc(4.5f) : _fb.Sc(5.5f);
            Int32 step = cnt > 12 ? _fb.Sc(15) : (cnt > 8 ? _fb.Sc(19) : _fb.Sc(24));
            Int32 startX = px + ((panelW - ((cnt - 1) * step)) / 2);
            for (Int32 d = 0; d < cnt; d++)
            {
                _fb.FillCircle(startX + (d * step), promptCy - _fb.Sc(5), dotR, white);
            }
        }
        else if (!String.IsNullOrEmpty(_desktopPinError))
        {
            String errTxt = LumuiLocale.T(_desktopPinError);
            Int32 ew = _fb.MeasureText(errTxt, _fb.Sc(16), 1);
            _fb.DrawText(px + ((panelW - ew) / 2), promptCy, errTxt, _fb.Sc(16), 1, errCol, panelW - _fb.Sc(24));
        }
        else
        {
            String prompt = LumuiLocale.T("Enter pin");
            Int32 pw = _fb.MeasureText(prompt, _fb.Sc(18), 1);
            _fb.DrawText(px + ((panelW - pw) / 2), promptCy, prompt, _fb.Sc(18), 1, white, panelW - _fb.Sc(24));
        }

        String[] keys = ["1", "2", "3", "4", "5", "6", "7", "8", "9", "OK", "0", "B"];
        Int32 padX = px + _fb.Sc(20);
        Int32 padY = py + _fb.Sc(92);
        UInt32 keyBg = FramebufferCanvas.Hex(0x464B53);
        UInt32 keyHover = FramebufferCanvas.Hex(0x5A606B);
        UInt32 keyMuted = FramebufferCanvas.Hex(0x2B2E35);

        for (Int32 i = 0; i < keys.Length; i++)
        {
            Int32 col = i % 3;
            Int32 row = i / 3;
            Int32 kx = padX + (col * (keyW + keyGap));
            Int32 ky = padY + (row * (keyH + keyGap));
            String k = keys[i];
            Boolean hov = _mouseX >= kx && _mouseX < kx + keyW && _mouseY >= ky && _mouseY < ky + keyH;

            if (k == "OK")
            {
                Boolean active = !inCooldown && _desktopPinBuffer.Length >= LumosPasscodeStore.MinPinLength;
                UInt32 bg = active ? th.Accent : keyMuted;
                _fb.FillRect(kx, ky, keyW, keyH, bg);
                _fb.DrawGlyphCentered(kx + (keyW / 2), ky + (keyH / 2), LumuiDesignTokens.Glyphs.Check, _fb.Sc(17), 3, active ? white : FramebufferCanvas.Rgba(255, 255, 255, 95));
                if (active) _hits.Add(new DesktopHit(kx, ky, keyW, keyH, "pin_ok"));
            }
            else if (k == "B")
            {
                Boolean active = _desktopPinBuffer.Length > 0;
                _fb.FillRect(kx, ky, keyW, keyH, hov && active ? keyHover : keyMuted);
                _fb.DrawGlyphCentered(kx + (keyW / 2), ky + (keyH / 2), LumuiDesignTokens.Glyphs.DeleteLeft, _fb.Sc(17), 3, active ? white : FramebufferCanvas.Rgba(255, 255, 255, 95));
                if (active) _hits.Add(new DesktopHit(kx, ky, keyW, keyH, "pin_back"));
            }
            else
            {
                _fb.FillRect(kx, ky, keyW, keyH, inCooldown ? keyMuted : (hov ? keyHover : keyBg));
                Int32 lw = _fb.MeasureText(k, _fb.Sc(22), 0);
                _fb.DrawText(kx + ((keyW - lw) / 2), ky + (keyH / 2) + _fb.Sc(8), k, _fb.Sc(22), 0, inCooldown ? FramebufferCanvas.Rgba(255, 255, 255, 85) : white, keyW);
                if (!inCooldown) _hits.Add(new DesktopHit(kx, ky, keyW, keyH, "pin_digit", k));
            }
        }
    }

    // -------------------------------------------------------------------------
    // 2. ALWAYS-VISIBLE TOP STATUS BAR + EXPANDED ACTION CENTER
    // -------------------------------------------------------------------------
    private void RenderDesktopTopStatusBar(LiteTheme th, Int32 barH)
    {
        Int32 w = _fb.Width;
        UInt32 barBg = th.IsDark ? FramebufferCanvas.Hex(0x10131A) : FramebufferCanvas.Hex(0xE9E6DE);
        _fb.FillRect(0, 0, w, barH, barBg);
        _fb.FillRect(0, barH - 1, w, 1, th.Hairline);

        Int32 cy = barH / 2;
        Int32 pad = _fb.Sc(16);

        // Left: clickable LUMOS icon + Start / current context label
        Int32 startBtnW = _fb.Sc(130);
        Boolean hovStart = _mouseX >= 0 && _mouseX < startBtnW && _mouseY >= 0 && _mouseY < barH;
        if (hovStart) _fb.FillRect(0, 0, startBtnW, barH - 1, th.Surface);
        RgbaImage? lumosIco = th.IsDark ? _rt.LumosIconLight : _rt.LumosIconDark;
        if (lumosIco is not null)
        {
            Int32 icoSz = _fb.Sc(18);
            UInt32 tint = _mode == DesktopViewMode.Start ? (th.Accent & 0x00FFFFFFU) : (th.Ink & 0x00FFFFFFU);
            LiteUiPrimitives.BlitIconFitTinted(_fb, lumosIco, pad - _fb.Sc(2), cy - (icoSz / 2), icoSz, icoSz, tint);
        }
        else
        {
            _fb.DrawGlyphCentered(pad + _fb.Sc(6), cy, LumuiDesignTokens.Glyphs.House, _fb.Sc(13), 3, _mode == DesktopViewMode.Start ? th.Accent : th.Ink);
        }
        String leftLbl = _mode switch
        {
            DesktopViewMode.Start => LumuiLocale.T("Start"),
            DesktopViewMode.AllApps => LumuiLocale.T("All apps"),
            DesktopViewMode.SingleApp => ResolveAppName(_activeAppId ?? "lumos"),
            DesktopViewMode.SplitMultitask => $"{ResolveAppName(_splitLeftAppId)} · {ResolveAppName(_splitRightAppId)}",
            _ => LumuiLocale.T("Start")
        };
        _fb.DrawText(pad + _fb.Sc(22), cy + _fb.Sc(5), leftLbl, _fb.Sc(13), 1, th.Ink, _fb.Sc(260));
        _hits.Add(new DesktopHit(0, 0, startBtnW, barH, "goto_start"));

        // Center: crisp live clock + subtle expand handle cue
        String timeStr = LumosClockSettings.FormatTime(LumosClockSettings.GetLocalNow());
        Int32 tw = _fb.MeasureText(timeStr, _fb.Sc(13.5f), 1);
        Int32 cx = w / 2;
        _fb.DrawText(cx - (tw / 2), cy + _fb.Sc(5), timeStr, _fb.Sc(13.5f), 1, th.Ink, tw + 8);
        _fb.DrawGlyphCentered(cx + (tw / 2) + _fb.Sc(12), cy + 1, _topDrawerOpen ? LumuiDesignTokens.Glyphs.ChevronUp : LumuiDesignTokens.Glyphs.ChevronDown, _fb.Sc(9), 3, th.Ink2);

        // Clicking middle/right of status bar toggles Action Center expansion!
        _hits.Add(new DesktopHit(startBtnW, 0, w - startBtnW, barH, "toggle_top_drawer"));

        // Right: Wi-Fi, Battery %, Volume, Split indicator
        Int32 rx = w - pad;
        String batStr = $"{_rt.BatteryPercent}%";
        Int32 bw = _fb.MeasureText(batStr, _fb.Sc(12.5f), 1);
        rx -= bw;
        _fb.DrawText(rx, cy + _fb.Sc(4), batStr, _fb.Sc(12.5f), 1, _rt.BatteryCharging ? th.Accent : th.Ink, bw + 6);
        rx -= _fb.Sc(16);
        _fb.DrawGlyphCentered(rx, cy, _rt.BatteryCharging ? LumuiDesignTokens.Glyphs.Bolt : LumuiDesignTokens.Glyphs.BatteryFull, _fb.Sc(13), 3, _rt.BatteryCharging ? th.Accent : th.Ink);

        rx -= _fb.Sc(24);
        _fb.DrawGlyphCentered(rx, cy, LumuiDesignTokens.Glyphs.Wifi, _fb.Sc(12.5f), 3, _rt.WifiOn ? th.Ink : th.Ink2);

        if (_rt.WiredHeadsetConnected || LumosAlsaAudioEngine.IsHeadphonesSelected())
        {
            rx -= _fb.Sc(22);
            _fb.DrawGlyphCentered(rx, cy, LumuiDesignTokens.Glyphs.Headphones, _fb.Sc(12), 3, th.Ink);
        }

        if (LumosBluetoothA2dpStreamer.IsConnected || LumosAlsaAudioEngine.IsBluetoothSelected())
        {
            rx -= _fb.Sc(22);
            _fb.DrawGlyphCentered(rx, cy, LumuiDesignTokens.Glyphs.Bluetooth, _fb.Sc(12), 3, th.Accent);
        }

        if (LumosAlsaAudioEngine.IsUsbSelected() && LumosCompanionAudioBridge.IsCompanionConnected)
        {
            rx -= _fb.Sc(22);
            _fb.DrawGlyphCentered(rx, cy, LumuiDesignTokens.Glyphs.Usb, _fb.Sc(12), 3, th.Accent);
        }

        rx -= _fb.Sc(24);
        _fb.DrawGlyphCentered(rx, cy, LumuiDesignTokens.Glyphs.VolumeHigh, _fb.Sc(12), 3, _rt.VolumePercent == 0 ? th.Hairline : th.Ink2);

        if (_openApps.Count > 0)
        {
            String openBadge = $"{_openApps.Count} open";
            Int32 ow = _fb.MeasureText(openBadge, _fb.Sc(11.5f), 0);
            rx -= ow + _fb.Sc(18);
            _fb.DrawText(rx, cy + _fb.Sc(4), openBadge, _fb.Sc(11.5f), 0, th.Ink2, ow + 8);
        }
    }

    private void RenderExpandedActionCenter(LiteTheme th, Int32 barH)
    {
        Int32 w = _fb.Width;
        Int32 h = _fb.Height;
        Boolean auraStyle = LumosPresentationRegistry.Current.IsAuraActionCenter || LumosPresentationRegistry.Current.IsAuraDesktop;
        Int32 fullDrawerH = Math.Min(h - barH - _fb.Sc(24), Math.Max(_fb.Sc(436), (h * 68) / 100));
        Int32 curH = Math.Max(1, (Int32)MathF.Round(fullDrawerH * _topDrawerAnim));
        _topDrawerBottomY = barH + curH;

        // Dim underlying content slightly
        Byte scrimAlpha = (Byte)Math.Clamp((Int32)MathF.Round(128.0f * _topDrawerAnim), 0, 128);
        _fb.FillRect(0, barH + curH, w, Math.Max(0, h - barH - curH), FramebufferCanvas.Rgba(0, 0, 0, scrimAlpha));

        // Modal hit barriers BEFORE Action Center controls so clicks inside the overlay never leak
        // to the Start screen / app underneath, and clicking the scrim below cleanly dismisses it.
        if (_topDrawerOpen)
        {
            _hits.Add(new DesktopHit(0, barH, w, Math.Max(0, h - barH), "dismiss_top_drawer"));
            _hits.Add(new DesktopHit(0, barH, w, curH, "top_drawer_noop"));
        }

        _fb.SetClip(0, barH, w, barH + curH);
        if (auraStyle)
        {
            UInt32 dTop = th.IsDark ? FramebufferCanvas.Rgba(26, 31, 40, 246) : FramebufferCanvas.Rgba(246, 249, 253, 248);
            UInt32 dBot = th.IsDark ? FramebufferCanvas.Rgba(14, 17, 23, 252) : FramebufferCanvas.Rgba(230, 238, 247, 252);
            _fb.FillVGradAlpha(0, barH, w, curH, dTop, dBot);
            _fb.FillRect(0, barH + curH - 2, w, 2, th.Accent);
        }
        else
        {
            UInt32 bg = th.IsDark ? FramebufferCanvas.Hex(0x141821) : FramebufferCanvas.Hex(0xF0EEE8);
            _fb.FillRect(0, barH, w, curH, bg);
            _fb.FillRect(0, barH + curH - 2, w, 2, th.Accent);
        }

        Int32 pad = _fb.Sc(28);
        Int32 topY = barH + _fb.Sc(14) - (fullDrawerH - curH);
        Int32 leftW = Math.Min(_fb.Sc(600), (w * 56) / 100);
        Int32 rightX = pad + leftW + _fb.Sc(30);
        Int32 rightW = Math.Max(_fb.Sc(220), w - rightX - pad);
        _topDrawerSplitX = rightX - _fb.Sc(16);
        UInt32 textInk = th.Ink;
        UInt32 textSub = th.Ink2;

        // Sticky header row inside the drawer
        _fb.DrawText(pad, topY + _fb.Sc(14), LumuiLocale.T("Quick actions"), _fb.Sc(12), 1, textSub, leftW - _fb.Sc(96));
        String custTxt = LumuiLocale.T("Customize ›");
        Int32 custW = _fb.MeasureText(custTxt, _fb.Sc(11.5f), 1);
        _fb.DrawText(pad + leftW - custW, topY + _fb.Sc(14), custTxt, _fb.Sc(11.5f), 1, th.Accent, custW + 6);
        if (_topDrawerOpen) _hits.Add(new DesktopHit(pad + leftW - custW - _fb.Sc(10), topY, custW + _fb.Sc(18), _fb.Sc(24), "qa_customize"));

        _fb.FillRect(rightX - _fb.Sc(16), topY + _fb.Sc(4), 1, Math.Max(0, curH - _fb.Sc(26)), th.Hairline);
        _fb.DrawText(rightX, topY + _fb.Sc(14), LumuiLocale.T("Timeline"), _fb.Sc(12), 1, textSub, rightW - _fb.Sc(80));
        IReadOnlyList<TimelineEntry> events = _rt.DesktopTimelineEvents;
        if (events.Count > 0)
        {
            String clrTxt = LumuiLocale.T("Clear all");
            Int32 cw = _fb.MeasureText(clrTxt, _fb.Sc(12), 1);
            Int32 cx = rightX + rightW - cw;
            _fb.DrawText(cx, topY + _fb.Sc(14), clrTxt, _fb.Sc(12), 1, th.Accent, cw + 8);
            if (_topDrawerOpen) _hits.Add(new DesktopHit(cx - _fb.Sc(8), topY, cw + _fb.Sc(16), _fb.Sc(24), "tl_clear"));
        }

        // Scrollable viewport region for both left (Quick actions + sliders) and right (Timeline)
        Int32 bodyTop = Math.Max(barH, topY + _fb.Sc(26));
        Int32 bodyBot = Math.Max(bodyTop + 1, barH + curH - _fb.Sc(12));
        Int32 bodyH = bodyBot - bodyTop;

        // ---- LEFT COLUMN: All pinned Quick Actions + desktop controls + Volume & Brightness sliders ----
        _rt.QuickActions.Load();
        IReadOnlyList<String> pinnedIds = _rt.QuickActions.PinnedIds;
        List<(String HitId, String? Arg, String Label, Int32 Glyph, Boolean Active)> qas = [];
        for (Int32 i = 0; i < pinnedIds.Count; i++)
        {
            String qid = pinnedIds[i];
            (Int32 glyph, _, String label, Boolean active, _, _) = _rt.ResolveQuickActionTileForDesktop(qid);
            qas.Add(("qa_dynamic", qid, LumuiLocale.T(label), glyph, active));
        }

        qas.Add(("toggle_split", null, LumuiLocale.T(_mode == DesktopViewMode.SplitMultitask ? "Exit split" : "Side by side"), LumuiDesignTokens.Glyphs.Columns, _mode == DesktopViewMode.SplitMultitask));
        qas.Add(("qa_lock", null, LumuiLocale.T("Lock"), LumuiDesignTokens.Glyphs.Lock, false));
        qas.Add(("qa_poweroff", null, LumuiLocale.T("Power off"), LumuiDesignTokens.Glyphs.PowerOff, false));

        UInt32 inactiveBg = auraStyle ? FramebufferCanvas.Rgba(42, 49, 60, 224) : (th.IsDark ? FramebufferCanvas.Hex(0x222836) : FramebufferCanvas.Hex(0xDFDCD2));
        UInt32 inactiveHoverBg = auraStyle ? FramebufferCanvas.Rgba(58, 67, 82, 236) : (th.IsDark ? FramebufferCanvas.Hex(0x2E3648) : FramebufferCanvas.Hex(0xD0CCC0));
        Int32 cols = Math.Clamp(leftW / _fb.Sc(106), 3, 5);
        Int32 gap = _fb.Sc(10);
        Int32 scrollBarReserve = _fb.Sc(10);
        Int32 contentLeftW = leftW - scrollBarReserve;
        Int32 tileW = (contentLeftW - ((cols - 1) * gap)) / cols;
        Int32 tileH = _fb.Sc(64);
        Int32 qaRows = Math.Max(1, (qas.Count + cols - 1) / cols);
        Int32 leftContentH = (qaRows * (tileH + gap)) + _fb.Sc(12) + _fb.Sc(98);
        _topDrawerLeftMaxScrollY = Math.Max(0, leftContentH - bodyH);
        _topDrawerLeftScrollY = Math.Clamp(_topDrawerLeftScrollY, 0, _topDrawerLeftMaxScrollY);

        _fb.SetClip(pad - 2, bodyTop, pad + leftW + 2, bodyBot);
        Int32 gridY = bodyTop - _topDrawerLeftScrollY;
        for (Int32 i = 0; i < qas.Count; i++)
        {
            Int32 c = i % cols;
            Int32 r = i / cols;
            Int32 tx = pad + (c * (tileW + gap));
            Int32 ty = gridY + (r * (tileH + gap));
            if (ty + tileH < bodyTop || ty > bodyBot) continue;

            Boolean hov = _mouseX >= tx && _mouseX < tx + tileW && _mouseY >= Math.Max(ty, bodyTop) && _mouseY < Math.Min(ty + tileH, bodyBot);
            if (auraStyle)
            {
                LiteUiPrimitives.DrawAuraSmokedCard(_fb, tx, ty, tileW, tileH, _fb.Sc(8), alpha: hov ? (Byte)242 : (Byte)218, isDark: th.IsDark);
                UInt32 fg = qas[i].Active ? th.Ink : th.Ink2;
                _fb.DrawGlyphCentered(tx + (tileW / 2), ty + _fb.Sc(23), qas[i].Glyph, _fb.Sc(16), 3, fg);
                Int32 lw = Math.Min(tileW - _fb.Sc(8), _fb.MeasureText(qas[i].Label, _fb.Sc(10.5f), 0));
                _fb.DrawText(tx + ((tileW - lw) / 2), ty + tileH - _fb.Sc(16), qas[i].Label, _fb.Sc(10.5f), 0, fg, tileW - _fb.Sc(8));
                _fb.FillRoundedRect(tx + _fb.Sc(8), ty + tileH - _fb.Sc(7), tileW - _fb.Sc(16), _fb.Sc(3), _fb.Sc(2), qas[i].Active ? th.Accent : (th.IsDark ? FramebufferCanvas.Hex(0x3B414A) : th.Hairline));
            }
            else
            {
                UInt32 tileBg = qas[i].Active ? th.Accent : (hov ? inactiveHoverBg : inactiveBg);
                UInt32 fg = qas[i].Active ? FramebufferCanvas.Hex(0xFFFFFF) : th.Ink;
                _fb.FillRect(tx, ty, tileW, tileH, tileBg);
                _fb.DrawGlyphCentered(tx + _fb.Sc(20), ty + _fb.Sc(22), qas[i].Glyph, _fb.Sc(16), 3, fg);
                _fb.DrawText(tx + _fb.Sc(10), ty + tileH - _fb.Sc(10), qas[i].Label, _fb.Sc(11.5f), 0, fg, tileW - _fb.Sc(16));
            }

            if (_topDrawerOpen)
            {
                Int32 hy0 = Math.Max(bodyTop, ty);
                Int32 hy1 = Math.Min(bodyBot, ty + tileH);
                if (hy1 > hy0) _hits.Add(new DesktopHit(tx, hy0, tileW, hy1 - hy0, qas[i].HitId, qas[i].Arg));
            }
        }

        // Volume & Brightness sliders
        Int32 sliderY = gridY + (qaRows * (tileH + gap)) + _fb.Sc(12);
        DrawDesktopSlider(pad, sliderY, contentLeftW, "Volume", _rt.VolumePercent, "vol_slider", th, auraStyle, bodyTop, bodyBot);
        DrawDesktopSlider(pad, sliderY + _fb.Sc(46), contentLeftW, "Phone brightness", _rt.BrightnessPercent, "brt_slider", th, auraStyle, bodyTop, bodyBot);

        if (_topDrawerLeftMaxScrollY > 0 && leftContentH > bodyH)
        {
            Int32 thumbH = Math.Max(_fb.Sc(24), (Int32)(((Int64)bodyH * bodyH) / leftContentH));
            Int32 thumbY = bodyTop + (Int32)(((Int64)_topDrawerLeftScrollY * (bodyH - thumbH)) / _topDrawerLeftMaxScrollY);
            _fb.FillRoundedRect(pad + leftW - _fb.Sc(4), thumbY, _fb.Sc(3), thumbH, _fb.Sc(2), th.Ink2);
        }

        // ---- RIGHT COLUMN: Scrollable Timeline notifications (all items!) ----
        Int32 rightContentW = rightW - scrollBarReserve;
        Int32 rowH = _fb.Sc(58);
        Int32 rowGap = _fb.Sc(8);
        Int32 rightContentH = events.Count == 0 ? _fb.Sc(48) : (events.Count * (rowH + rowGap));
        _topDrawerRightMaxScrollY = Math.Max(0, rightContentH - bodyH);
        _topDrawerRightScrollY = Math.Clamp(_topDrawerRightScrollY, 0, _topDrawerRightMaxScrollY);

        _fb.SetClip(rightX - 2, bodyTop, rightX + rightW + 2, bodyBot);
        Int32 ny = bodyTop + _fb.Sc(2) - _topDrawerRightScrollY;
        if (events.Count == 0)
        {
            _fb.DrawText(rightX, ny + _fb.Sc(26), LumuiLocale.T("No recent notifications"), _fb.Sc(14), 0, textSub, rightContentW);
        }
        else
        {
            for (Int32 i = 0; i < events.Count; i++)
            {
                TimelineEntry ev = events[i];
                if (ny + rowH >= bodyTop && ny <= bodyBot)
                {
                    if (auraStyle)
                    {
                        LiteUiPrimitives.DrawAuraSmokedCard(_fb, rightX, ny, rightContentW, rowH, _fb.Sc(8), alpha: 214, isDark: th.IsDark);
                        _fb.FillRoundedRect(rightX + _fb.Sc(4), ny + _fb.Sc(8), _fb.Sc(3), rowH - _fb.Sc(16), _fb.Sc(2), LiteUiPrimitives.BrandColorForApp(ev.AppId, th.Accent));
                    }
                    else
                    {
                        _fb.FillRect(rightX, ny, rightContentW, rowH, th.Surface);
                        _fb.FillRect(rightX, ny, _fb.Sc(3), rowH, LiteUiPrimitives.BrandColorForApp(ev.AppId, th.Accent));
                    }

                    _fb.DrawText(rightX + _fb.Sc(14), ny + _fb.Sc(21), LumuiLocale.T(ev.Title), _fb.Sc(13), 1, textInk, rightContentW - _fb.Sc(48));
                    _fb.DrawText(rightX + _fb.Sc(14), ny + _fb.Sc(41), LumuiLocale.T(ev.Body), _fb.Sc(12), 0, textSub, rightContentW - _fb.Sc(48));
                    if (ev.IsDismissible)
                    {
                        Int32 dx = rightX + rightContentW - _fb.Sc(28);
                        _fb.DrawGlyphCentered(dx + _fb.Sc(10), ny + (rowH / 2), LumuiDesignTokens.Glyphs.Close, _fb.Sc(12), 3, textSub);
                        if (_topDrawerOpen)
                        {
                            Int32 hy0 = Math.Max(bodyTop, ny);
                            Int32 hy1 = Math.Min(bodyBot, ny + rowH);
                            if (hy1 > hy0) _hits.Add(new DesktopHit(dx - _fb.Sc(4), hy0, _fb.Sc(32), hy1 - hy0, "tl_dismiss", ev.Id));
                        }
                    }
                }

                ny += rowH + rowGap;
            }
        }

        if (_topDrawerRightMaxScrollY > 0 && rightContentH > bodyH)
        {
            Int32 thumbH = Math.Max(_fb.Sc(24), (Int32)(((Int64)bodyH * bodyH) / rightContentH));
            Int32 thumbY = bodyTop + (Int32)(((Int64)_topDrawerRightScrollY * (bodyH - thumbH)) / _topDrawerRightMaxScrollY);
            _fb.FillRoundedRect(rightX + rightW - _fb.Sc(4), thumbY, _fb.Sc(3), thumbH, _fb.Sc(2), th.Ink2);
        }

        _fb.ResetClip();
    }

    private void DrawDesktopSlider(Int32 x, Int32 y, Int32 w, String label, Int32 pct, String actionId, LiteTheme th, Boolean auraStyle = false, Int32 clipTop = 0, Int32 clipBot = Int32.MaxValue)
    {
        if (y + _fb.Sc(36) < clipTop || y > clipBot) return;

        UInt32 lblCol = th.Ink2;
        UInt32 valCol = th.Ink;
        UInt32 trackCol = th.Hairline;
        _fb.DrawText(x, y + _fb.Sc(12), LumuiLocale.T(label), _fb.Sc(12), 0, lblCol, w - _fb.Sc(48));
        String val = $"{pct}%";
        Int32 vw = _fb.MeasureText(val, _fb.Sc(12), 1);
        _fb.DrawText(x + w - vw, y + _fb.Sc(12), val, _fb.Sc(12), 1, valCol, vw + 6);

        Int32 trackY = y + _fb.Sc(24);
        Int32 trackH = _fb.Sc(6);
        Int32 fillW = Math.Clamp((w * pct) / 100, 0, w);
        if (auraStyle)
        {
            Int32 rad = Math.Max(2, trackH / 2);
            _fb.FillRoundedRect(x, trackY, w, trackH, rad, th.IsDark ? FramebufferCanvas.Rgba(255, 255, 255, 34) : trackCol);
            if (fillW > 0) _fb.FillRoundedRect(x, trackY, Math.Max(trackH, fillW), trackH, rad, th.Accent);
            Int32 knobR = _fb.Sc(7);
            Int32 knobCx = x + Math.Clamp(fillW, knobR, Math.Max(knobR, w - knobR));
            Int32 knobCy = trackY + (trackH / 2);
            _fb.FillCircle(knobCx, knobCy, knobR, FramebufferCanvas.Hex(0xFFFFFF));
            _fb.CircleOutline(knobCx, knobCy, knobR, _fb.Sc(1.5f), th.Accent);
        }
        else
        {
            _fb.FillRect(x, trackY, w, trackH, trackCol);
            _fb.FillRect(x, trackY, fillW, trackH, th.Accent);
            _fb.FillRect(x + Math.Clamp(fillW - _fb.Sc(4), 0, Math.Max(0, w - _fb.Sc(8))), trackY - _fb.Sc(4), _fb.Sc(8), trackH + _fb.Sc(8), valCol);
        }

        if (_topDrawerOpen)
        {
            Int32 hy0 = Math.Max(clipTop, trackY - _fb.Sc(12));
            Int32 hy1 = Math.Min(clipBot, trackY + _fb.Sc(18));
            if (hy1 > hy0) _hits.Add(new DesktopHit(x, hy0, w, hy1 - hy0, actionId));
        }
    }

    // -------------------------------------------------------------------------
    // 3. BOTTOM HOT-EDGE EXPANDER & OPEN APPS SWITCHER (NO TASKBAR!)
    // -------------------------------------------------------------------------
    private void RenderBottomEdgeExpanderHint(LiteTheme th)
    {
        Int32 w = _fb.Width;
        Int32 h = _fb.Height;
        Boolean auraStyle = LumosPresentationRegistry.Current.IsAuraDesktop || LumosPresentationRegistry.Current.IsAuraTaskSwitcher;
        Int32 pillW = _fb.Sc(176);
        Int32 pillH = _fb.Sc(28);
        Int32 px = (w - pillW) / 2;
        Int32 py = h - pillH;
        String openTitle = LumuiLocale.T("Open apps");
        String lbl = _openApps.Count > 0 ? $"{openTitle} ({_openApps.Count})" : openTitle;

        if (auraStyle)
        {
            UInt32 topC = th.IsDark ? FramebufferCanvas.Rgba(44, 52, 66, 236) : FramebufferCanvas.Rgba(248, 251, 255, 240);
            UInt32 botC = th.IsDark ? FramebufferCanvas.Rgba(22, 26, 35, 246) : FramebufferCanvas.Rgba(222, 230, 242, 246);
            Int32 rad = _fb.Sc(10);
            _fb.FillGlossyRoundedRect(px, py - _fb.Sc(4), pillW, pillH + _fb.Sc(4), rad, topC, botC, glossySheen: true);
            _fb.StrokeRoundedRect(px, py - _fb.Sc(4), pillW, pillH + _fb.Sc(4), rad, 1, th.IsDark ? FramebufferCanvas.Rgba(255, 255, 255, 86) : th.Hairline);
            _fb.DrawGlyphCentered(px + _fb.Sc(18), py + (pillH / 2) - _fb.Sc(1), LumuiDesignTokens.Glyphs.ChevronUp, _fb.Sc(10), 3, th.InkAccent);
            _fb.DrawText(px + _fb.Sc(30), py + _fb.Sc(17), lbl, _fb.Sc(12), 1, th.Ink, pillW - _fb.Sc(36));
        }
        else
        {
            _fb.FillRect(0, h - _fb.Sc(3), w, _fb.Sc(3), th.Accent);
            _fb.FillRect(px, py, pillW, pillH, th.Accent);
            _fb.DrawGlyphCentered(px + _fb.Sc(18), py + (pillH / 2), LumuiDesignTokens.Glyphs.ChevronUp, _fb.Sc(10), 3, FramebufferCanvas.Hex(0xFFFFFF));
            _fb.DrawText(px + _fb.Sc(30), py + _fb.Sc(18), lbl, _fb.Sc(12), 1, FramebufferCanvas.Hex(0xFFFFFF), pillW - _fb.Sc(36));
        }

        _hits.Add(new DesktopHit(px - _fb.Sc(20), py - _fb.Sc(8), pillW + _fb.Sc(40), pillH + _fb.Sc(8), "open_bottom_drawer"));
    }

    private void RenderBottomOpenAppsDrawer(LiteTheme th)
    {
        Int32 w = _fb.Width;
        Int32 h = _fb.Height;
        Boolean auraStyle = LumosPresentationRegistry.Current.IsAuraDesktop || LumosPresentationRegistry.Current.IsAuraTaskSwitcher;
        Boolean glossy = LumosPresentationRegistry.Current.AuraGlossyIcons;
        Int32 fullH = _fb.Sc(auraStyle ? 220 : 212);
        Int32 curH = Math.Max(1, (Int32)MathF.Round(fullH * _bottomDrawerAnim));
        Int32 topY = h - curH;
        _bottomDrawerTopY = topY;

        Byte scrimAlpha = (Byte)Math.Clamp((Int32)MathF.Round(122.0f * _bottomDrawerAnim), 0, 122);
        _fb.FillRect(0, DesktopStatusBarH, w, Math.Max(0, topY - DesktopStatusBarH), FramebufferCanvas.Rgba(0, 0, 0, scrimAlpha));

        if (_bottomDrawerOpen)
        {
            _hits.Add(new DesktopHit(0, DesktopStatusBarH, w, Math.Max(0, topY - DesktopStatusBarH), "dismiss_bottom_drawer"));
            _hits.Add(new DesktopHit(0, topY, w, curH, "bottom_drawer_noop"));
        }

        UInt32 bg = th.IsDark ? FramebufferCanvas.Hex(0x141821) : FramebufferCanvas.Hex(0xECEAE3);
        UInt32 hdrInk = th.Ink2;
        _fb.SetClip(0, topY, w, h);
        if (auraStyle)
        {
            UInt32 bTop = th.IsDark ? FramebufferCanvas.Rgba(26, 32, 42, 246) : FramebufferCanvas.Rgba(244, 248, 252, 248);
            UInt32 bBot = th.IsDark ? FramebufferCanvas.Rgba(12, 15, 21, 252) : FramebufferCanvas.Rgba(226, 234, 244, 252);
            _fb.FillVGradAlpha(0, topY, w, curH, bTop, bBot);
            _fb.FillRect(0, topY, w, 1, th.IsDark ? FramebufferCanvas.Rgba(255, 255, 255, 76) : th.Hairline);
        }
        else
        {
            _fb.FillRect(0, topY, w, curH, bg);
            _fb.FillRect(0, topY, w, 2, th.Accent);
        }

        Int32 pad = _fb.Sc(24);
        Int32 hdrY = topY + _fb.Sc(24);
        _fb.DrawText(pad, hdrY, LumuiLocale.T("Open apps"), _fb.Sc(12.5f), 1, hdrInk, _fb.Sc(180));

        if (_openApps.Count > 0)
        {
            String closeAll = LumuiLocale.T("Close all");
            Int32 cw = _fb.MeasureText(closeAll, _fb.Sc(12), 1);
            if (auraStyle)
            {
                Int32 btnW = cw + _fb.Sc(20);
                Int32 btnH = _fb.Sc(24);
                Int32 bx = w - pad - btnW;
                Int32 by = topY + _fb.Sc(9);
                UInt32 pTop = th.IsDark ? FramebufferCanvas.Rgba(62, 70, 84, 224) : FramebufferCanvas.Rgba(250, 252, 255, 236);
                UInt32 pBot = th.IsDark ? FramebufferCanvas.Rgba(32, 37, 46, 238) : FramebufferCanvas.Rgba(220, 228, 238, 242);
                _fb.FillGlossyRoundedRect(bx, by, btnW, btnH, _fb.Sc(12), pTop, pBot, glossySheen: true);
                _fb.StrokeRoundedRect(bx, by, btnW, btnH, _fb.Sc(12), 1, th.IsDark ? FramebufferCanvas.Rgba(255, 255, 255, 74) : th.Hairline);
                _fb.DrawText(bx + _fb.Sc(10), by + _fb.Sc(16), closeAll, _fb.Sc(11.5f), 1, th.Ink, cw + 4);
                if (_bottomDrawerOpen) _hits.Add(new DesktopHit(bx, by, btnW, btnH, "close_all_apps"));
            }
            else
            {
                Int32 cx = w - pad - cw;
                _fb.DrawText(cx, hdrY, closeAll, _fb.Sc(12.5f), 1, th.Accent, cw + 8);
                if (_bottomDrawerOpen) _hits.Add(new DesktopHit(cx - _fb.Sc(8), topY + _fb.Sc(6), cw + _fb.Sc(16), _fb.Sc(26), "close_all_apps"));
            }
        }

        Int32 cardW = _fb.Sc(196);
        Int32 cardH = _fb.Sc(146);
        Int32 cardGap = _fb.Sc(16);
        Int32 totalCards = 1 + _openApps.Count;
        Int32 totalRowW = (totalCards * cardW) + (Math.Max(0, totalCards - 1) * cardGap);
        _bottomDrawerMaxScrollX = Math.Max(0, totalRowW - (w - (pad * 2)));
        _bottomDrawerScrollX = Math.Clamp(_bottomDrawerScrollX, 0, _bottomDrawerMaxScrollX);

        Int32 cy = topY + _fb.Sc(44);
        Int32 cxPos = pad - _bottomDrawerScrollX;
        Int32 cardRad = _fb.Sc(10);

        // Card 0: Start card (Aura smoked glass with prismatic header vs Mosaic solid tile)
        Boolean hovStart = _mouseX >= cxPos && _mouseX < cxPos + cardW && _mouseY >= cy && _mouseY < cy + cardH;
        if (auraStyle)
        {
            LiteUiPrimitives.DrawAuraSmokedCard(_fb, cxPos, cy, cardW, cardH, cardRad, alpha: hovStart ? (Byte)240 : (Byte)218, isDark: th.IsDark);
            Int32 pInset = _fb.Sc(6);
            Int32 pW = cardW - (pInset * 2);
            Int32 pH = _fb.Sc(102);
            LiteUiPrimitives.DrawAuraPrismWallpaper(_fb, cxPos + pInset, cy + pInset, pW, pH, dimAlpha: (Byte)(th.IsDark ? 48 : 24), isDark: th.IsDark);
            _fb.StrokeRoundedRect(cxPos + pInset, cy + pInset, pW, pH, _fb.Sc(6), 1, FramebufferCanvas.Rgba(255, 255, 255, 76));
            LiteUiPrimitives.DrawAuraGridLauncherGlyph(_fb, cxPos + (cardW / 2), cy + pInset + (pH / 2), _fb.Sc(30), FramebufferCanvas.Hex(0xFFFFFF));

            Int32 footY = cy + pInset + pH;
            Int32 footH = cardH - (pInset + pH);
            _fb.DrawGlyphCentered(cxPos + _fb.Sc(18), footY + (footH / 2), LumuiDesignTokens.Glyphs.House, _fb.Sc(12), 4, th.InkAccent);
            _fb.DrawText(cxPos + _fb.Sc(32), footY + (footH / 2) + _fb.Sc(4), LumuiLocale.T("Start"), _fb.Sc(12.5f), 1, th.Ink, cardW - _fb.Sc(42));
            if (hovStart || _mode == DesktopViewMode.Start)
            {
                _fb.StrokeRoundedRect(cxPos, cy, cardW, cardH, cardRad, 2, th.Accent);
            }
        }
        else
        {
            _fb.FillRect(cxPos, cy, cardW, cardH, th.Accent);
            _fb.DrawGlyphCentered(cxPos + (cardW / 2), cy + _fb.Sc(58), LumuiDesignTokens.Glyphs.House, _fb.Sc(32), 3, FramebufferCanvas.Hex(0xFFFFFF));
            _fb.DrawText(cxPos + _fb.Sc(12), cy + cardH - _fb.Sc(14), LumuiLocale.T("Start"), _fb.Sc(13.5f), 1, FramebufferCanvas.Hex(0xFFFFFF), cardW - _fb.Sc(24));
            if (hovStart || _mode == DesktopViewMode.Start)
            {
                _fb.StrokeRect(cxPos, cy, cardW, cardH, 2, FramebufferCanvas.Hex(0xFFFFFF));
            }
        }

        if (_bottomDrawerOpen) _hits.Add(new DesktopHit(cxPos, cy, cardW, cardH, "goto_start"));
        cxPos += cardW + cardGap;

        // Open desktop app cards (most recently used first)
        for (Int32 i = _openApps.Count - 1; i >= 0; i--)
        {
            DesktopAppInstance inst = _openApps[i];
            if (cxPos + cardW > 0 && cxPos < w)
            {
                Boolean active = (_mode == DesktopViewMode.SingleApp && inst.AppId.Equals(_activeAppId, StringComparison.OrdinalIgnoreCase)) ||
                                 (_mode == DesktopViewMode.SplitMultitask &&
                                  (inst.AppId.Equals(_splitLeftAppId, StringComparison.OrdinalIgnoreCase) ||
                                   inst.AppId.Equals(_splitRightAppId, StringComparison.OrdinalIgnoreCase)));
                Boolean hov = _mouseX >= cxPos && _mouseX < cxPos + cardW && _mouseY >= cy && _mouseY < cy + cardH;

                if (auraStyle)
                {
                    LiteUiPrimitives.DrawAuraSmokedCard(_fb, cxPos, cy, cardW, cardH, cardRad, alpha: hov ? (Byte)242 : (Byte)218, isDark: th.IsDark);
                    Int32 pInset = _fb.Sc(6);
                    Int32 pW = cardW - (pInset * 2);
                    Int32 pH = _fb.Sc(102);
                    if (!_fb.IsVectorRecordOnly && inst.Thumbnail is not null && inst.ThumbW == cardW && inst.ThumbH == _fb.Sc(110))
                    {
                        _fb.BlitSubRectOpaque(inst.Thumbnail, pW, pH, cxPos + pInset, cy + pInset);
                    }
                    else
                    {
                        UInt32 brand = LiteUiPrimitives.BrandColorForApp(inst.AppId, th.Accent);
                        UInt32 pvTop = th.IsDark ? LiteUiPrimitives.DarkenColor(brand, 0.42f) : LiteUiPrimitives.LightenColor(brand, 0.55f);
                        UInt32 pvBot = th.IsDark ? FramebufferCanvas.Rgba(16, 20, 28, 232) : FramebufferCanvas.Rgba(234, 240, 248, 236);
                        _fb.FillGlossyRoundedRect(cxPos + pInset, cy + pInset, pW, pH, _fb.Sc(6), pvTop, pvBot, glossySheen: false);
                        Int32 icoSz = _fb.Sc(48);
                        LiteUiPrimitives.DrawAuraBespokeIcon(_fb, inst.AppId, cxPos + (cardW / 2) - (icoSz / 2), cy + pInset + ((pH - icoSz) / 2), icoSz, glossy);
                    }

                    _fb.StrokeRoundedRect(cxPos + pInset, cy + pInset, pW, pH, _fb.Sc(6), 1, th.IsDark ? FramebufferCanvas.Rgba(255, 255, 255, 48) : th.Hairline);

                    Int32 footY = cy + pInset + pH;
                    Int32 footH = cardH - (pInset + pH);
                    Int32 miniSz = _fb.Sc(20);
                    LiteUiPrimitives.DrawAuraBespokeIcon(_fb, inst.AppId, cxPos + _fb.Sc(10), footY + ((footH - miniSz) / 2), miniSz, glossy);
                    _fb.DrawText(cxPos + _fb.Sc(36), footY + (footH / 2) + _fb.Sc(4), ResolveAppName(inst.AppId), _fb.Sc(12.5f), 1, th.Ink, cardW - _fb.Sc(46));

                    if (active || hov)
                    {
                        _fb.StrokeRoundedRect(cxPos, cy, cardW, cardH, cardRad, 2, active ? th.Accent : (th.IsDark ? FramebufferCanvas.Rgba(255, 255, 255, 160) : th.Ink));
                    }

                    if (_bottomDrawerOpen)
                    {
                        _hits.Add(new DesktopHit(cxPos, cy, cardW, cardH, "switch_app", inst.AppId));

                        Int32 bSz = _fb.Sc(24);
                        Int32 bGap = _fb.Sc(6);
                        Int32 bY = cy + pInset + _fb.Sc(6);
                        Int32 closeX = cxPos + cardW - pInset - _fb.Sc(6) - bSz;
                        Int32 splitX = closeX - bSz - bGap;
                        UInt32 bTop = th.IsDark ? FramebufferCanvas.Rgba(68, 76, 90, 224) : FramebufferCanvas.Rgba(250, 252, 255, 236);
                        UInt32 bBot = th.IsDark ? FramebufferCanvas.Rgba(28, 33, 42, 240) : FramebufferCanvas.Rgba(218, 226, 238, 244);
                        UInt32 bBrd = th.IsDark ? FramebufferCanvas.Rgba(255, 255, 255, 84) : th.Hairline;
                        UInt32 bFg = th.IsDark ? FramebufferCanvas.Hex(0xFFFFFF) : th.Ink;

                        _fb.FillGlossyRoundedRect(splitX, bY, bSz, bSz, _fb.Sc(6), bTop, bBot, glossySheen: true);
                        _fb.StrokeRoundedRect(splitX, bY, bSz, bSz, _fb.Sc(6), 1, bBrd);
                        _fb.DrawGlyphCentered(splitX + (bSz / 2), bY + (bSz / 2), LumuiDesignTokens.Glyphs.Columns, _fb.Sc(10), 4, bFg);
                        _hits.Add(new DesktopHit(splitX, bY, bSz, bSz, "pair_split", inst.AppId));

                        _fb.FillGlossyRoundedRect(closeX, bY, bSz, bSz, _fb.Sc(6), bTop, bBot, glossySheen: true);
                        _fb.StrokeRoundedRect(closeX, bY, bSz, bSz, _fb.Sc(6), 1, bBrd);
                        _fb.DrawGlyphCentered(closeX + (bSz / 2), bY + (bSz / 2), LumuiDesignTokens.Glyphs.Close, _fb.Sc(10.5f), 4, bFg);
                        _hits.Add(new DesktopHit(closeX, bY, bSz, bSz, "close_app", inst.AppId));
                    }
                }
                else
                {
                    Int32 thumbH = _fb.Sc(110);
                    _fb.FillRect(cxPos, cy, cardW, cardH, th.Surface);

                    if (!_fb.IsVectorRecordOnly && inst.Thumbnail is not null && inst.ThumbW == cardW && inst.ThumbH == thumbH)
                    {
                        _fb.BlitSubRectOpaque(inst.Thumbnail, cardW, thumbH, cxPos, cy);
                    }
                    else
                    {
                        _fb.FillRect(cxPos, cy, cardW, thumbH, LiteUiPrimitives.BrandColorForApp(inst.AppId, th.Accent));
                        _fb.DrawGlyphCentered(cxPos + (cardW / 2), cy + (thumbH / 2), LiteUiPrimitives.IconForApp(inst.AppId), _fb.Sc(30), 3, FramebufferCanvas.Hex(0xFFFFFF));
                    }

                    Int32 barY = cy + thumbH;
                    Int32 barH2 = cardH - thumbH;
                    _fb.FillRect(cxPos, barY, cardW, barH2, th.IsDark ? FramebufferCanvas.Hex(0x1E2330) : FramebufferCanvas.Hex(0xFFFFFF));
                    _fb.DrawGlyphCentered(cxPos + _fb.Sc(14), barY + (barH2 / 2), LiteUiPrimitives.IconForApp(inst.AppId), _fb.Sc(12), 3, LiteUiPrimitives.BrandColorForApp(inst.AppId, th.Accent));
                    _fb.DrawText(cxPos + _fb.Sc(28), barY + _fb.Sc(21), ResolveAppName(inst.AppId), _fb.Sc(12.5f), 1, th.Ink, cardW - _fb.Sc(38));

                    if (active || hov)
                    {
                        _fb.StrokeRect(cxPos, cy, cardW, cardH, 2, active ? th.Accent : th.Ink);
                    }
                    else
                    {
                        _fb.StrokeRect(cxPos, cy, cardW, cardH, 1, th.Hairline);
                    }

                    if (_bottomDrawerOpen)
                    {
                        _hits.Add(new DesktopHit(cxPos, cy, cardW, cardH, "switch_app", inst.AppId));

                        Int32 badgeR = _fb.Sc(12);
                        Int32 badgeGap = _fb.Sc(6);
                        Int32 badgeY = cy + badgeR + _fb.Sc(6);
                        Int32 closeCx = cxPos + cardW - badgeR - _fb.Sc(6);
                        Int32 splitCx = closeCx - (badgeR * 2) - badgeGap;
                        UInt32 badgeFill = FramebufferCanvas.Hex(0x14171F);
                        UInt32 whiteFg = FramebufferCanvas.Hex(0xFFFFFF);

                        _fb.FillCircle(splitCx, badgeY, badgeR, badgeFill);
                        _fb.CircleOutline(splitCx, badgeY, badgeR, _fb.Sc(1.6f), whiteFg);
                        _fb.DrawGlyphCentered(splitCx, badgeY, LumuiDesignTokens.Glyphs.Columns, _fb.Sc(10), 4, whiteFg);
                        _hits.Add(new DesktopHit(splitCx - badgeR, badgeY - badgeR, badgeR * 2, badgeR * 2, "pair_split", inst.AppId));

                        _fb.FillCircle(closeCx, badgeY, badgeR, badgeFill);
                        _fb.CircleOutline(closeCx, badgeY, badgeR, _fb.Sc(1.6f), whiteFg);
                        _fb.DrawGlyphCentered(closeCx, badgeY, LumuiDesignTokens.Glyphs.Close, _fb.Sc(10.5f), 4, whiteFg);
                        _hits.Add(new DesktopHit(closeCx - badgeR, badgeY - badgeR, badgeR * 2, badgeR * 2, "close_app", inst.AppId));
                    }
                }
            }

            cxPos += cardW + cardGap;
        }

        _fb.ResetClip();
    }

    // -------------------------------------------------------------------------
    // 4B. AURA DESKTOP WORKSPACE (Prismatic Wallpaper, Smoked Glass Widgets, Bespoke Icons & Curved Wave Dock)
    // -------------------------------------------------------------------------
    private void RenderAuraDesktopTopBar(LiteTheme th, Int32 barH)
    {
        Int32 w = _fb.Width;
        UInt32 accent = th.InkAccent;
        UInt32 topC = th.IsDark ? FramebufferCanvas.Rgba(24, 28, 34, 224) : FramebufferCanvas.Rgba(246, 249, 253, 228);
        UInt32 botC = th.IsDark ? FramebufferCanvas.Rgba(10, 12, 16, 238) : FramebufferCanvas.Rgba(228, 236, 245, 240);
        _fb.FillVGradAlpha(0, 0, w, barH, topC, botC);
        _fb.FillRect(0, barH - 1, w, 1, th.Hairline);

        Int32 cy = barH / 2;
        Int32 startBtnW = _fb.Sc(148);
        Boolean hovStart = _mouseX >= 0 && _mouseX < startBtnW && _mouseY >= 0 && _mouseY < barH;
        if (hovStart)
        {
            _fb.FillRect(0, 0, startBtnW, barH - 1, th.IsDark ? FramebufferCanvas.Rgba(255, 255, 255, 22) : FramebufferCanvas.Rgba(0, 0, 0, 14));
        }

        _fb.DrawGlyphCentered(_fb.Sc(18), cy, LumuiDesignTokens.Glyphs.Lightbulb, _fb.Sc(13), 4, accent);
        String leftLbl = _mode switch
        {
            DesktopViewMode.AllApps => LumuiLocale.T("All apps"),
            DesktopViewMode.SingleApp => ResolveAppName(_activeAppId ?? "app"),
            DesktopViewMode.SplitMultitask => LumuiLocale.T("Side by side"),
            _ => "Aura"
        };
        _fb.DrawText(_fb.Sc(32), cy + _fb.Sc(4), leftLbl, _fb.Sc(12.5f), 1, th.Ink, startBtnW - _fb.Sc(38));
        _hits.Add(new DesktopHit(0, 0, startBtnW, barH, "goto_start"));

        // Clicking anywhere on the top bar right of Start expands/collapses Action Center!
        _hits.Add(new DesktopHit(startBtnW, 0, Math.Max(1, w - startBtnW), barH, "toggle_top_drawer"));

        // Center clock + expand chevron cue
        String clk = LumosClockSettings.FormatTime(LumosClockSettings.GetLocalNow());
        Int32 cw = _fb.MeasureText(clk, _fb.Sc(13), 1);
        Int32 cx = (w - cw) / 2;
        _fb.DrawText(cx, cy + _fb.Sc(4), clk, _fb.Sc(13), 1, th.Ink, cw + 8);
        _fb.DrawGlyphCentered(cx + cw + _fb.Sc(12), cy, _topDrawerOpen ? LumuiDesignTokens.Glyphs.ChevronUp : LumuiDesignTokens.Glyphs.ChevronDown, _fb.Sc(9), 3, th.Ink2);

        // Right indicators (Open badge, Volume, USB, BT, Headset, Wi-Fi, Accent Battery %)
        Int32 rx = w - _fb.Sc(16);
        String batStr = $"{_rt.BatteryPercent}%";
        Int32 bw = _fb.MeasureText(batStr, _fb.Sc(12), 1);
        rx -= bw;
        _fb.DrawText(rx, cy + _fb.Sc(4), batStr, _fb.Sc(12), 1, th.Ink, bw + 6);
        rx -= _fb.Sc(24);
        _fb.DrawGlyphCentered(rx, cy, _rt.BatteryCharging ? LumuiDesignTokens.Glyphs.Bolt : LumuiDesignTokens.Glyphs.BatteryFull, _fb.Sc(13), 4, accent);
        rx -= _fb.Sc(24);
        _fb.DrawGlyphCentered(rx, cy, LumuiDesignTokens.Glyphs.Wifi, _fb.Sc(12.5f), 3, _rt.WifiOn ? th.Ink : th.Ink2);
        if (_rt.WiredHeadsetConnected || LumosAlsaAudioEngine.IsHeadphonesSelected())
        {
            rx -= _fb.Sc(22);
            _fb.DrawGlyphCentered(rx, cy, LumuiDesignTokens.Glyphs.Headphones, _fb.Sc(12), 3, th.Ink);
        }

        if (LumosBluetoothA2dpStreamer.IsConnected || LumosAlsaAudioEngine.IsBluetoothSelected())
        {
            rx -= _fb.Sc(22);
            _fb.DrawGlyphCentered(rx, cy, LumuiDesignTokens.Glyphs.Bluetooth, _fb.Sc(12), 3, accent);
        }

        if (LumosAlsaAudioEngine.IsUsbSelected() && LumosCompanionAudioBridge.IsCompanionConnected)
        {
            rx -= _fb.Sc(22);
            _fb.DrawGlyphCentered(rx, cy, LumuiDesignTokens.Glyphs.Usb, _fb.Sc(12), 3, accent);
        }

        rx -= _fb.Sc(24);
        _fb.DrawGlyphCentered(rx, cy, LumuiDesignTokens.Glyphs.VolumeHigh, _fb.Sc(12.5f), 3, _rt.VolumePercent == 0 ? th.Hairline : th.Ink2);

        if (_openApps.Count > 0)
        {
            String openBadge = $"{_openApps.Count} open";
            Int32 ow = _fb.MeasureText(openBadge, _fb.Sc(11.5f), 0);
            rx -= ow + _fb.Sc(18);
            _fb.DrawText(rx, cy + _fb.Sc(4), openBadge, _fb.Sc(11.5f), 0, th.Ink2, ow + 8);
        }
    }

    private void RenderAuraDesktopStartScreen(LiteTheme th, Int32 barH)
    {
        _rt.RefreshLiveTileMetricsIfStale();
        Int32 w = _fb.Width;
        Int32 h = _fb.Height;
        Boolean glossy = LumosPresentationRegistry.Current.AuraGlossyIcons;

        // Fast static-layer cache for software raster mode (skipped in LD02 vector mode where recording takes <0.5 ms!)
        Boolean usePixelCache = !_fb.IsVectorRecordOnly;
        Int32 cacheKey = usePixelCache ? ComputeAuraStartCacheKey(w, h, barH, th, glossy) : 0;
        if (usePixelCache && _auraStartLayerW == w && _auraStartLayerH == h && _auraStartLayerKey == cacheKey &&
            _auraStartLayerCache.Length == w * h)
        {
            _fb.RestoreBackbufferFrom(_auraStartLayerCache);
            for (Int32 hi = 0; hi < _auraStartCachedHits.Count; hi++)
            {
                _hits.Add(_auraStartCachedHits[hi]);
            }

            return;
        }

        Int32 hitsBefore = _hits.Count;

        // 1. Custom chosen Home wallpaper or Aura silk wallpaper
        RgbaImage? customWall = _rt.GetDesktopHomeWallpaper(w, h);
        if (customWall is not null)
        {
            _fb.BlitOpaque(customWall, 0, 0);
        }
        else
        {
            LiteUiPrimitives.DrawAuraPrismWallpaper(_fb, 0, 0, w, h, isDark: th.IsDark);
        }

        Int32 padL = _fb.Sc(30);
        Int32 mediaY = barH + _fb.Sc(24);
        Int32 widMax = Math.Max(_fb.Sc(200), (w * 35) / 100);
        Int32 widW = Math.Clamp(_fb.Sc(384), Math.Min(_fb.Sc(280), widMax), widMax);
        Int32 dockH = _fb.Sc(62);
        Int32 dockY = h - dockH;

        // 2. Left-column Unified LUMUI Live Widgets (synced directly from AuraLayout + LumuiLiveDataHub!)
        List<String> deskWidgets = [];
        IReadOnlyList<AuraHomeItem> allAura = _rt.AuraLayout.AllItems;
        for (Int32 i = 0; i < allAura.Count && deskWidgets.Count < 4; i++)
        {
            if (allAura[i].IsWidget && !deskWidgets.Contains(allAura[i].AppId, StringComparer.OrdinalIgnoreCase))
            {
                deskWidgets.Add(allAura[i].AppId);
            }
        }

        if (deskWidgets.Count == 0)
        {
            deskWidgets.Add("video");
            deskWidgets.Add("weather");
        }

        Int32 curWy = mediaY;
        Int32 maxWidgetBottom = dockY - _fb.Sc(22);
        for (Int32 wi = 0; wi < deskWidgets.Count; wi++)
        {
            String wAppId = deskWidgets[wi];
            LumuiLiveCardData? card = LumuiLiveDataHub.Get(wAppId);
            Int32 cardH = String.Equals(wAppId, "weather", StringComparison.OrdinalIgnoreCase) ? _fb.Sc(104) : _fb.Sc(92);
            if (curWy + cardH > maxWidgetBottom) break;

            LiteUiPrimitives.DrawAuraSmokedCard(_fb, padL, curWy, widW, cardH, _fb.Sc(8), alpha: 188, isDark: th.IsDark);

            if (String.Equals(wAppId, "video", StringComparison.OrdinalIgnoreCase))
            {
                Int32 thW = _fb.Sc(80);
                Int32 thH = _fb.Sc(58);
                Int32 thX = padL + _fb.Sc(12);
                Int32 thY = curWy + ((cardH - thH) / 2);
                _fb.FillVGradAlpha(thX, thY, thW, thH, FramebufferCanvas.Hex(0x883A76), FramebufferCanvas.Hex(0x283C58));
                _fb.StrokeRect(thX, thY, thW, thH, 1, FramebufferCanvas.Rgba(255, 255, 255, 110));
                _fb.DrawGlyphCentered(thX + (thW / 2), thY + (thH / 2), LumuiDesignTokens.Glyphs.Play, _fb.Sc(15), 4, FramebufferCanvas.Hex(0xFFFFFF));

                Int32 actW = _fb.Sc(44);
                Int32 act2X = padL + widW - actW;
                Int32 act1X = act2X - actW;
                _fb.FillRect(act1X, curWy + _fb.Sc(12), 1, cardH - _fb.Sc(24), th.Hairline);
                _fb.FillRect(act2X, curWy + _fb.Sc(12), 1, cardH - _fb.Sc(24), th.Hairline);
                _fb.DrawGlyphCentered(act1X + (actW / 2), curWy + (cardH / 2), LumuiDesignTokens.Glyphs.Camera, _fb.Sc(15), 4, th.Ink2);
                _fb.DrawGlyphCentered(act2X + (actW / 2), curWy + (cardH / 2), LumuiDesignTokens.Glyphs.Search, _fb.Sc(15), 3, th.Ink);

                Int32 mTxtX = thX + thW + _fb.Sc(12);
                Int32 mTxtW = Math.Max(_fb.Sc(60), act1X - mTxtX - _fb.Sc(8));
                _fb.DrawText(mTxtX, curWy + _fb.Sc(30), !String.IsNullOrWhiteSpace(card?.PrimaryMetric) ? card.PrimaryMetric : LumuiLocale.T("Media Library"), _fb.Sc(14), 1, th.Ink, mTxtW);
                _fb.DrawText(mTxtX, curWy + _fb.Sc(50), !String.IsNullOrWhiteSpace(card?.SecondaryLine) ? card.SecondaryLine : LumuiLocale.T("Watch videos and play music"), _fb.Sc(11.5f), 0, th.Ink2, mTxtW);
                _fb.DrawText(mTxtX, curWy + _fb.Sc(70), !String.IsNullOrWhiteSpace(card?.TertiaryLine) ? card.TertiaryLine : LumuiLocale.T("Tap to open"), _fb.Sc(11), 1, th.Ink, mTxtW);
                _hits.Add(new DesktopHit(padL, curWy, act1X - padL, cardH, "launch_app", "video"));
                _hits.Add(new DesktopHit(act1X, curWy, actW, cardH, "launch_app", "camera"));
                _hits.Add(new DesktopHit(act2X, curWy, actW, cardH, "goto_allapps"));
            }
            else if (String.Equals(wAppId, "weather", StringComparison.OrdinalIgnoreCase))
            {
                LiteUiPrimitives.DrawAuraWeatherSunCloud(_fb, padL + _fb.Sc(50), curWy + (cardH / 2), _fb.Sc(72));
                DateTime now = LumosClockSettings.GetLocalNow();
                String clkBig = card is { IsActive: true } && !String.IsNullOrWhiteSpace(card.PrimaryMetric)
                    ? card.PrimaryMetric
                    : LumosClockSettings.FormatTime(now);
                Int32 tempPx = _fb.Sc(34);
                Int32 tempX = padL + _fb.Sc(94);
                _fb.DrawText(tempX, curWy + _fb.Sc(60), clkBig, tempPx, 0, th.Ink, _fb.Sc(112));

                Int32 wInfoX = tempX + _fb.MeasureText(clkBig, tempPx, 0) + _fb.Sc(14);
                Int32 wInfoW = Math.Max(_fb.Sc(90), (padL + widW) - wInfoX - _fb.Sc(12));
                _fb.DrawText(wInfoX, curWy + _fb.Sc(40), !String.IsNullOrWhiteSpace(card?.BadgeText) ? card.BadgeText : LumuiLocale.T("Weather"), _fb.Sc(13.5f), 1, th.Ink, wInfoW);
                _fb.DrawText(wInfoX, curWy + _fb.Sc(62), !String.IsNullOrWhiteSpace(card?.SecondaryLine) ? card.SecondaryLine : LumosClockSettings.FormatDate(now), _fb.Sc(11.5f), 0, th.Ink2, wInfoW);
                _fb.DrawText(wInfoX, curWy + _fb.Sc(82), $"{_rt.BatteryPercent}% · {LumuiLocale.T(_rt.WifiOn ? "Connected" : "Offline")}", _fb.Sc(11), 0, th.InkAccent, wInfoW);
                _hits.Add(new DesktopHit(padL, curWy, widW, cardH, "launch_app", "weather"));
            }
            else
            {
                Int32 badgeSz = _fb.Sc(50);
                Int32 bx = padL + _fb.Sc(14);
                Int32 by = curWy + ((cardH - badgeSz) / 2);
                _fb.FillRoundedRect(bx, by, badgeSz, badgeSz, _fb.Sc(10), LiteUiPrimitives.BrandColorForApp(wAppId, th.Accent));
                _fb.StrokeRoundedRect(bx, by, badgeSz, badgeSz, _fb.Sc(10), 1, FramebufferCanvas.Rgba(255, 255, 255, 96));
                _fb.DrawGlyphCentered(bx + (badgeSz / 2), by + (badgeSz / 2), LiteUiPrimitives.IconForApp(wAppId), _fb.Sc(22), 3, FramebufferCanvas.Hex(0xFFFFFF));

                Int32 tx = bx + badgeSz + _fb.Sc(14);
                Int32 tw = Math.Max(_fb.Sc(80), (padL + widW) - tx - _fb.Sc(12));
                String wTitle = ResolveAppName(wAppId);
                String hdr = !String.IsNullOrWhiteSpace(card?.BadgeText) ? $"{wTitle} · {card.BadgeText}" : wTitle;
                _fb.DrawText(tx, curWy + _fb.Sc(26), hdr, _fb.Sc(11), 1, th.Ink2, tw);
                _fb.DrawText(tx, curWy + _fb.Sc(51), !String.IsNullOrWhiteSpace(card?.PrimaryMetric) ? card.PrimaryMetric : wTitle, _fb.Sc(17), 1, th.Ink, tw);
                _fb.DrawText(tx, curWy + _fb.Sc(73), !String.IsNullOrWhiteSpace(card?.SecondaryLine) ? card.SecondaryLine : LumuiLocale.T("Tap to open"), _fb.Sc(11.5f), 0, th.Ink2, tw);
                _hits.Add(new DesktopHit(padL, curWy, widW, cardH, "launch_app", wAppId));
            }

            curWy += cardH + _fb.Sc(16);
        }

        // 3. Right-side Bespoke Tactile Desktop App Icon Grid with dark charcoal pill labels
        String[] deskApps =
        [
            "messenger", "mail", "video", "music", "photos", "browser",
            "maps", "weather", "calendar", "notes", "files", "tasks",
            "calculator", "compass", "recorder", "camera", "battery", "settings"
        ];

        Int32 gridX = padL + widW + _fb.Sc(24);
        Int32 gridAvailW = Math.Max(_fb.Sc(300), w - gridX - padL);
        Int32 cols = Math.Clamp(gridAvailW / _fb.Sc(106), 3, 6);
        Int32 cellW = gridAvailW / cols;
        Int32 iconSz = _fb.Sc(56);
        Int32 rowH = iconSz + _fb.Sc(42);

        for (Int32 i = 0; i < deskApps.Length; i++)
        {
            String appId = deskApps[i];
            Int32 col = i % cols;
            Int32 row = i / cols;
            Int32 cx = gridX + (col * cellW) + (cellW / 2);
            Int32 iy = mediaY + (row * rowH);
            if (iy + rowH > dockY - _fb.Sc(18)) break;

            LiteUiPrimitives.DrawAuraBespokeIcon(_fb, appId, cx - (iconSz / 2), iy, iconSz, glossy);
            String lbl = ResolveAppName(appId);
            LiteUiPrimitives.DrawAuraPillLabel(_fb, cx, iy + iconSz + _fb.Sc(7), lbl, cellW - _fb.Sc(6), isDark: th.IsDark);
            _hits.Add(new DesktopHit(gridX + (col * cellW), iy, cellW, rowH - _fb.Sc(6), "launch_app", appId));
        }

        // 5. Curved Translucent Bottom Dock
        Single deskValleyHalf = 0.12f;
        LiteUiPrimitives.DrawAuraWaveDock(_fb, 0, dockY, w, dockH, 0, 1, bgDimAlpha: 0, valleyHalfWidth: deskValleyHalf, isDark: th.IsDark);

        String customLeft = LumosPresentationRegistry.Current.AuraDockLeftAppId;
        String customRight = LumosPresentationRegistry.Current.AuraDockRightAppId;
        List<String> leftList = [customLeft];
        foreach (String fallback in new[] { "messenger", "browser", "photos" })
        {
            if (leftList.Count < 3 && !leftList.Contains(fallback, StringComparer.OrdinalIgnoreCase)) leftList.Add(fallback);
        }

        List<String> rightList = [customRight];
        foreach (String fallback in new[] { "mail", "maps", "settings" })
        {
            if (rightList.Count < 3 && !rightList.Contains(fallback, StringComparer.OrdinalIgnoreCase)) rightList.Add(fallback);
        }

        String[] leftDockApps = [.. leftList];
        String[] rightDockApps = [.. rightList];
        Int32 dIconSz = _fb.Sc(42);
        UInt32 lime = th.Accent;

        // Centered 4x4 App Drawer button sitting neatly in the tight valley basin
        Int32 centerCx = w / 2;
        Int32 centerCy = dockY + (dockH / 2) - _fb.Sc(3);
        Int32 centerHitW = Math.Max(_fb.Sc(96), (Int32)(w * deskValleyHalf * 1.4f));
        LiteUiPrimitives.DrawAuraGridLauncherGlyph(_fb, centerCx, centerCy, _fb.Sc(28), th.IsDark ? FramebufferCanvas.Hex(0xFFFFFF) : FramebufferCanvas.Hex(0x18202C));
        _hits.Add(new DesktopHit(centerCx - (centerHitW / 2), dockY, centerHitW, dockH, "goto_allapps"));

        // Flat elevated outer shoulders: [0 .. shoulderW] on left and [w - shoulderW .. w] on right
        Int32 shoulderW = Math.Max(_fb.Sc(220), (Int32)(w * (0.5f - deskValleyHalf)));
        Int32 outerMargin = Math.Max(padL, _fb.Sc(38));
        Int32 usableShoulder = Math.Max(_fb.Sc(160), shoulderW - outerMargin - _fb.Sc(28));
        Int32 slotStep = Math.Min(_fb.Sc(86), usableShoulder / Math.Max(1, leftDockApps.Length));
        Int32 shoulderIconCy = dockY + (dockH / 2) + _fb.Sc(2);

        for (Int32 i = 0; i < leftDockApps.Length; i++)
        {
            String did = leftDockApps[i];
            Int32 scx = outerMargin + (slotStep / 2) + (i * slotStep);
            LiteUiPrimitives.DrawAuraBespokeIcon(_fb, did, scx - (dIconSz / 2), shoulderIconCy - (dIconSz / 2), dIconSz, glossy);
            if (FindAppInstance(did) is not null)
            {
                _fb.FillRect(scx - _fb.Sc(10), dockY + dockH - _fb.Sc(5), _fb.Sc(20), _fb.Sc(3), lime);
            }

            _hits.Add(new DesktopHit(scx - (slotStep / 2), dockY, slotStep, dockH, "launch_app", did));
        }

        for (Int32 i = 0; i < rightDockApps.Length; i++)
        {
            String did = rightDockApps[i];
            Int32 revIdx = (rightDockApps.Length - 1) - i;
            Int32 scx = w - outerMargin - (slotStep / 2) - (revIdx * slotStep);
            LiteUiPrimitives.DrawAuraBespokeIcon(_fb, did, scx - (dIconSz / 2), shoulderIconCy - (dIconSz / 2), dIconSz, glossy);
            if (FindAppInstance(did) is not null)
            {
                _fb.FillRect(scx - _fb.Sc(10), dockY + dockH - _fb.Sc(5), _fb.Sc(20), _fb.Sc(3), lime);
            }

            _hits.Add(new DesktopHit(scx - (slotStep / 2), dockY, slotStep, dockH, "launch_app", did));
        }

        if (usePixelCache)
        {
            _fb.CopyBackbufferTo(ref _auraStartLayerCache);
            _auraStartLayerW = w;
            _auraStartLayerH = h;
            _auraStartLayerKey = cacheKey;
            _auraStartCachedHits.Clear();
            for (Int32 hi = hitsBefore; hi < _hits.Count; hi++)
            {
                _auraStartCachedHits.Add(_hits[hi]);
            }
        }
    }

    private Int32 ComputeAuraStartCacheKey(Int32 w, Int32 h, Int32 barH, LiteTheme th, Boolean glossy)
    {
        HashCode hc = new();
        hc.Add(w);
        hc.Add(h);
        hc.Add(barH);
        hc.Add(_fb.Scale);
        hc.Add(th.IsDark);
        hc.Add(th.Accent);
        hc.Add(glossy);
        hc.Add(_rt.BatteryPercent);
        hc.Add(_rt.WifiOn);
        hc.Add(LumosPresentationRegistry.Current.AuraDockLeftAppId, StringComparer.OrdinalIgnoreCase);
        hc.Add(LumosPresentationRegistry.Current.AuraDockRightAppId, StringComparer.OrdinalIgnoreCase);
        hc.Add(_rt.GetDesktopHomeWallpaper(w, h)?.Width ?? 0);
        hc.Add(LumuiLocale.CurrentLanguage, StringComparer.OrdinalIgnoreCase);
        hc.Add(LumosClockSettings.FormatTime(LumosClockSettings.GetLocalNow()), StringComparer.Ordinal);
        IReadOnlyList<AuraHomeItem> allAura = _rt.AuraLayout.AllItems;
        for (Int32 i = 0; i < allAura.Count; i++)
        {
            if (!allAura[i].IsWidget) continue;
            String id = allAura[i].AppId;
            hc.Add(id, StringComparer.OrdinalIgnoreCase);
            LumuiLiveCardData? c = LumuiLiveDataHub.Get(id);
            hc.Add(c?.PrimaryMetric, StringComparer.Ordinal);
            hc.Add(c?.SecondaryLine, StringComparer.Ordinal);
            hc.Add(c?.TertiaryLine, StringComparer.Ordinal);
            hc.Add(c?.BadgeText, StringComparer.Ordinal);
        }

        for (Int32 i = 0; i < _openApps.Count; i++)
        {
            hc.Add(_openApps[i].AppId, StringComparer.OrdinalIgnoreCase);
        }

        return hc.ToHashCode();
    }

    // -------------------------------------------------------------------------
    // 4. HORIZONTAL MOSAIC START SCREEN
    // -------------------------------------------------------------------------
    private void RenderWindows8StartScreen(LiteTheme th, Int32 barH)
    {
        Int32 w = _fb.Width;
        Int32 h = _fb.Height;
        Int32 padL = _fb.Sc(54);
        Int32 headerY = barH + _fb.Sc(44);

        // Editorial Start header (keep "Start" consistent — tile corner overlays already indicate edit mode)
        _fb.DrawText(padL, headerY + _fb.Sc(34), LumuiLocale.T("Start"), _fb.Sc(40), 6, th.Ink, _fb.Sc(260));

        // Right-side header controls: rightmost circled downward arrow (matching phone Start circled arrow!),
        // followed by Side-by-side and Lock circular outline actions, plus Done button when in Edit Mode.
        Int32 rx = w - padL;
        Int32 btnR = _fb.Sc(19);
        Int32 btnCy = headerY + _fb.Sc(20);

        if (_startEditMode)
        {
            rx -= btnR;
            _fb.FillCircle(rx, btnCy, btnR, th.Accent);
            _fb.DrawGlyphCentered(rx, btnCy, LumuiDesignTokens.Glyphs.Check, _fb.Sc(14), 3, FramebufferCanvas.Hex(0xFFFFFF));
            _hits.Add(new DesktopHit(rx - btnR, btnCy - btnR, btnR * 2, btnR * 2, "exit_edit_mode"));
            rx -= btnR + _fb.Sc(14);
        }

        // Circled downward arrow -> Apps view (exact same anchor position as circled upward arrow on Apps!)
        rx -= btnR;
        DrawDesktopCircleAction(rx, btnCy, btnR, LumuiDesignTokens.Glyphs.ArrowDown, "goto_allapps", th);
        rx -= btnR + _fb.Sc(14);

        // Side-by-side multitask shortcut
        rx -= btnR;
        DrawDesktopCircleAction(rx, btnCy, btnR, LumuiDesignTokens.Glyphs.Columns, "toggle_split", th);
        rx -= btnR + _fb.Sc(14);

        // Lock button
        rx -= btnR;
        DrawDesktopCircleAction(rx, btnCy, btnR, LumuiDesignTokens.Glyphs.Lock, "qa_lock", th);
        Int32 searchAnchorRight = rx - btnR;

        // Live type-to-search pill when user starts typing on Start
        if (!String.IsNullOrEmpty(_startSearchQuery))
        {
            Int32 sbW = _fb.Sc(260);
            Int32 sbH = _fb.Sc(36);
            Int32 sbX = searchAnchorRight - sbW - _fb.Sc(18);
            Int32 sbY = btnCy - (sbH / 2);
            _fb.FillRect(sbX, sbY, sbW, sbH, th.Surface);
            _fb.StrokeRect(sbX, sbY, sbW, sbH, 2, th.Accent);
            _fb.DrawGlyphCentered(sbX + _fb.Sc(16), btnCy, LumuiDesignTokens.Glyphs.Search, _fb.Sc(13), 3, th.Accent);
            _fb.DrawText(sbX + _fb.Sc(32), btnCy + _fb.Sc(5), _startSearchQuery, _fb.Sc(14), 0, th.Ink, sbW - _fb.Sc(62));
            _fb.DrawGlyphCentered(sbX + sbW - _fb.Sc(16), btnCy, LumuiDesignTokens.Glyphs.Close, _fb.Sc(12), 3, th.Ink2);
            _hits.Add(new DesktopHit(sbX + sbW - _fb.Sc(32), sbY, _fb.Sc(32), sbH, "clear_search"));
        }

        // If typing search query on Start, show filtered live results cleanly
        Int32 gridTop = headerY + _fb.Sc(68);
        Int32 gridAvailH = Math.Max(_fb.Sc(280), h - gridTop - _fb.Sc(36));

        if (!String.IsNullOrWhiteSpace(_startSearchQuery))
        {
            RenderFilteredSearchTiles(th, padL, gridTop, w - (padL * 2), gridAvailH);
            return;
        }

        // Compute horizontal Mosaic grid geometry honoring LUMUI Presentation Pack tile spacing
        LumosResolvedPresentation pres = LumosPresentationRegistry.Current;
        Int32 gap = _fb.Sc(pres.TileGapDp);
        Int32 unit = Math.Clamp((gridAvailH - (5 * gap) - _fb.Sc(28)) / 6, _fb.Sc(48), _fb.Sc(88));
        Int32 pitch = unit + gap;
        Int32 tilesTop = gridTop + _fb.Sc(26) + Math.Max(0, (gridAvailH - _fb.Sc(26) - (6 * unit) - (5 * gap)) / 3);

        // Group 1: User's actual Pinned Start tiles laid out horizontally in 6-unit-tall columns!
        IReadOnlyList<StartTileEntry> pinned = _rt.StartLayout.Tiles;
        Int32 group1X = padL - _startScrollX;
        Int32 group1Cols = PackHorizontalTileGroup(pinned, "Pinned", group1X, tilesTop, unit, gap, pitch, isPinned: true);

        // Group 2: Quick launch unpinned core apps to the right so the widescreen Start canvas is rich & balanced!
        String[] quickIds = ["browser", "files", "notes", "tasks", "weather", "maps", "settings", "terminal", "calculator", "clock", "battery", "people"];
        List<StartTileEntry> quickEntries = [];
        for (Int32 i = 0; i < quickIds.Length && quickEntries.Count < 8; i++)
        {
            String qid = quickIds[i];
            if (_rt.StartLayout.IsPinned(qid)) continue;
            StartTileSize sz = quickEntries.Count < 2 ? StartTileSize.Wide : StartTileSize.Medium;
            quickEntries.Add(new StartTileEntry(qid, 0, 0, sz));
        }

        Int32 groupGap = _fb.Sc(46);
        Int32 group2X = group1X + (group1Cols * pitch) + groupGap;
        Int32 group2Cols = quickEntries.Count > 0
            ? PackHorizontalTileGroup(quickEntries, "Apps", group2X, tilesTop, unit, gap, pitch, isPinned: false)
            : 0;

        Int32 totalContentW = padL + (group1Cols * pitch) + (group2Cols > 0 ? (groupGap + (group2Cols * pitch)) : 0) + padL;
        _startMaxScrollX = Math.Max(0, totalContentW - w);
        _startScrollX = Math.Clamp(_startScrollX, 0, _startMaxScrollX);

        // Draw subtle group labels
        _fb.SetClip(0, barH, w, h);
        _fb.DrawText(group1X, tilesTop - _fb.Sc(12), LumuiLocale.T("Pinned"), _fb.Sc(14), 0, th.Ink2, _fb.Sc(200));
        if (group2Cols > 0)
        {
            _fb.DrawText(group2X, tilesTop - _fb.Sc(12), LumuiLocale.T("Quick launch"), _fb.Sc(14), 0, th.Ink2, _fb.Sc(200));
        }

        // Render all visible Start tiles (+ floating dragged tile on top when rearranging!)
        DesktopTileCard? draggedCard = null;
        for (Int32 i = 0; i < _startCards.Count; i++)
        {
            DesktopTileCard card = _startCards[i];
            if (_dragTileActive && card.IsPinned && card.AppId.Equals(_dragTileAppId, StringComparison.OrdinalIgnoreCase))
            {
                draggedCard = card;
                _fb.FillRect(card.X, card.Y, card.W, card.H, FramebufferCanvas.Rgba(255, 255, 255, 18));
                _fb.StrokeRect(card.X, card.Y, card.W, card.H, 2, th.Hairline);
                continue;
            }

            if (card.X + card.W <= 0 || card.X >= w) continue;
            RenderDesktopMosaicTile(card, th);
        }

        if (draggedCard is { } dc)
        {
            Int32 fx = _mouseX - _dragTileOffX;
            Int32 fy = _mouseY - _dragTileOffY;
            _fb.FillRect(fx + _fb.Sc(8), fy + _fb.Sc(10), dc.W, dc.H, FramebufferCanvas.Rgba(0, 0, 0, 120));
            DesktopTileCard lifted = dc with { X = fx, Y = fy };
            RenderDesktopMosaicTile(lifted, th, isDraggedFloating: true);
        }

        // Subtle horizontal scrollbar & circled scroll arrows when Start overflows horizontally
        if (_startMaxScrollX > 4 && !_bottomHintVisible && !_bottomDrawerOpen)
        {
            Int32 trackW = Math.Max(_fb.Sc(120), w - (padL * 2));
            Int32 thumbW = Math.Clamp((Int32)(((Int64)w * trackW) / totalContentW), Math.Min(_fb.Sc(48), trackW), trackW);
            Int32 travel = Math.Max(1, trackW - thumbW);
            Int32 thumbX = padL + (Int32)(((Int64)_startScrollX * travel) / _startMaxScrollX);
            _fb.FillRect(padL, h - _fb.Sc(12), trackW, _fb.Sc(3), th.Hairline);
            _fb.FillRect(thumbX, h - _fb.Sc(12), thumbW, _fb.Sc(3), th.Accent);

            Int32 scrollR = _fb.Sc(16);
            Int32 scrollCy = tilesTop + ((6 * unit + 5 * gap) / 2);
            if (_startScrollTargetX > 4f)
            {
                DrawDesktopCircleAction(_fb.Sc(24), scrollCy, scrollR, LumuiDesignTokens.Glyphs.ArrowLeft, "start_scroll_left", th);
            }

            if (_startScrollTargetX < _startMaxScrollX - 4f)
            {
                DrawDesktopCircleAction(w - _fb.Sc(24), scrollCy, scrollR, LumuiDesignTokens.Glyphs.ArrowRight, "start_scroll_right", th);
            }
        }

        _fb.ResetClip();
    }

    private Int32 PackHorizontalTileGroup(
        IReadOnlyList<StartTileEntry> entries,
        String groupLabel,
        Int32 originX,
        Int32 originY,
        Int32 unit,
        Int32 gap,
        Int32 pitch,
        Boolean isPinned)
    {
        const Int32 rows = 6;
        const Int32 maxCols = 48;
        Boolean[,] occ = new Boolean[maxCols, rows];
        Int32 maxUsedCol = 0;

        for (Int32 i = 0; i < entries.Count; i++)
        {
            StartTileEntry e = entries[i];
            Int32 sc = e.SpanCols;
            Int32 sr = e.SpanRows;
            Boolean placed = false;

            Int32 colStep = sc == 1 ? 1 : 2;
            for (Int32 c = 0; c <= maxCols - sc && !placed; c += colStep)
            {
                for (Int32 r = 0; r <= rows - sr && !placed; r++)
                {
                    if (IsSlotFree(occ, c, r, sc, sr))
                    {
                        MarkSlot(occ, c, r, sc, sr);
                        Int32 tx = originX + (c * pitch);
                        Int32 ty = originY + (r * pitch);
                        Int32 tw = (sc * unit) + ((sc - 1) * gap);
                        Int32 th = (sr * unit) + ((sr - 1) * gap);
                        _startCards.Add(new DesktopTileCard(e.AppId, groupLabel, tx, ty, tw, th, e.Size, isPinned));
                        if (c + sc > maxUsedCol) maxUsedCol = c + sc;
                        placed = true;
                    }
                }
            }

            if (!placed)
            {
                for (Int32 c = 0; c <= maxCols - sc && !placed; c++)
                {
                    for (Int32 r = 0; r <= rows - sr && !placed; r++)
                    {
                        if (IsSlotFree(occ, c, r, sc, sr))
                        {
                            MarkSlot(occ, c, r, sc, sr);
                            Int32 tx = originX + (c * pitch);
                            Int32 ty = originY + (r * pitch);
                            Int32 tw = (sc * unit) + ((sc - 1) * gap);
                            Int32 th = (sr * unit) + ((sr - 1) * gap);
                            _startCards.Add(new DesktopTileCard(e.AppId, groupLabel, tx, ty, tw, th, e.Size, isPinned));
                            if (c + sc > maxUsedCol) maxUsedCol = c + sc;
                            placed = true;
                        }
                    }
                }
            }
        }

        return Math.Max(4, maxUsedCol);
    }

    private static Boolean IsSlotFree(Boolean[,] occ, Int32 c, Int32 r, Int32 sc, Int32 sr)
    {
        for (Int32 dc = 0; dc < sc; dc++)
        {
            for (Int32 dr = 0; dr < sr; dr++)
            {
                if (occ[c + dc, r + dr]) return false;
            }
        }

        return true;
    }

    private static void MarkSlot(Boolean[,] occ, Int32 c, Int32 r, Int32 sc, Int32 sr)
    {
        for (Int32 dc = 0; dc < sc; dc++)
        {
            for (Int32 dr = 0; dr < sr; dr++)
            {
                occ[c + dc, r + dr] = true;
            }
        }
    }

    private void RenderDesktopMosaicTile(in DesktopTileCard card, LiteTheme th, Boolean isDraggedFloating = false)
    {
        Boolean hov = !_topDrawerOpen && !_bottomDrawerOpen && _contextMenuAppId is null &&
                      _mouseX >= card.X && _mouseX < card.X + card.W &&
                      _mouseY >= card.Y && _mouseY < card.Y + card.H;
        UInt32 white = FramebufferCanvas.Hex(0xFFFFFF);
        UInt32 bg = LiteUiPrimitives.BrandColorForApp(card.AppId, th.Accent);

        // Full-bleed photography on Calendar Hero & Photos tiles (matching LUMOS mobile editorial look)
        RgbaImage? photo = card.AppId == "calendar" && card.Size == StartTileSize.Hero
            ? _rt.DesktopHeroPhoto
            : (card.AppId == "photos" ? _rt.DesktopPhotosTile : null);

        if (photo is not null)
        {
            _fb.BlitScaledFill(photo, card.X, card.Y, card.W, card.H);
            _fb.FillVGradAlpha(card.X, card.Y + (card.H / 2), card.W, card.H - (card.H / 2), FramebufferCanvas.Rgba(0, 0, 0, 0), FramebufferCanvas.Rgba(0, 0, 0, 175));
        }
        else
        {
            Int32 deskWallW = Math.Max(_fb.Width, (Int32)MathF.Round(_fb.Width * 1.25f));
            RgbaImage? mosaicDeskWall = _rt.GetDesktopHomeWallpaper(deskWallW, _fb.Height);
            Boolean isLiveDeskTile = card.AppId is "calendar" or "photos" or "clock" or "battery" or "compass" or "weather";
            if (mosaicDeskWall is not null && !isLiveDeskTile)
            {
                Int32 maxPx = Math.Max(0, mosaicDeskWall.Width - _fb.Width);
                Int32 parX = -Math.Clamp((Int32)MathF.Round(_startScrollX * 0.42f), 0, maxPx);
                _fb.SetClip(Math.Max(0, card.X), Math.Max(0, card.Y), Math.Min(_fb.Width, card.X + card.W), Math.Min(_fb.Height, card.Y + card.H));
                _fb.BlitOpaque(mosaicDeskWall, parX, 0);
                _fb.FillVGradAlpha(card.X, card.Y, card.W, card.H, FramebufferCanvas.Rgba(8, 10, 14, 30), FramebufferCanvas.Rgba(8, 10, 14, 120));
                _fb.ResetClip();
            }
            else
            {
                _fb.FillRect(card.X, card.Y, card.W, card.H, bg);
            }
        }

        // Live tile content for key OS tiles
        String appName = ResolveAppName(card.AppId);
        if (card.AppId == "calendar" && card.Size is StartTileSize.Hero or StartTileSize.Wide)
        {
            DateTime now = LumosClockSettings.GetLocalNow();
            CalendarMeeting? next = LumosCalendarStore.GetFirstUpcomingForTodayOrNext(now);
            _fb.DrawText(card.X + _fb.Sc(14), card.Y + _fb.Sc(34), LumuiLocale.FormatShortWeekdayDay(now).ToUpperInvariant(), _fb.Sc(14), 1, white, card.W - _fb.Sc(28));
            if (next is not null)
            {
                _fb.DrawText(card.X + _fb.Sc(14), card.Y + card.H - _fb.Sc(46), next.Title, _fb.Sc(20), 1, white, card.W - _fb.Sc(28));
                if (!String.IsNullOrEmpty(next.Time))
                {
                    _fb.DrawText(card.X + _fb.Sc(14), card.Y + card.H - _fb.Sc(26), next.Time, _fb.Sc(13), 0, FramebufferCanvas.Rgba(255, 255, 255, 210), card.W - _fb.Sc(28));
                }
            }
        }
        else if (card.AppId == "battery" && card.Size != StartTileSize.Small)
        {
            String pct = $"{_rt.BatteryPercent}%";
            Int32 pw = _fb.MeasureText(pct, _fb.Sc(36), 6);
            _fb.DrawText(card.X + ((card.W - pw) / 2), card.Y + (card.H / 2) + _fb.Sc(8), pct, _fb.Sc(36), 6, white, card.W - _fb.Sc(16));
        }
        else if (card.AppId == "clock" && card.Size != StartTileSize.Small)
        {
            String clk = LumosClockSettings.GetLocalNow().ToString("HH:mm", CultureInfo.InvariantCulture);
            Int32 cw = _fb.MeasureText(clk, _fb.Sc(32), 6);
            _fb.DrawText(card.X + ((card.W - cw) / 2), card.Y + (card.H / 2) + _fb.Sc(8), clk, _fb.Sc(32), 6, white, card.W - _fb.Sc(16));
        }
        else
        {
            Int32 iconSz = card.Size == StartTileSize.Small ? _fb.Sc(22) : (card.Size == StartTileSize.Hero ? _fb.Sc(54) : _fb.Sc(36));
            Int32 iconCy = card.Size == StartTileSize.Small ? (card.Y + (card.H / 2)) : (card.Y + (card.H / 2) - _fb.Sc(8));
            _fb.DrawGlyphCentered(card.X + (card.W / 2), iconCy, LiteUiPrimitives.IconForApp(card.AppId), iconSz, 3, white);
        }

        // Uniform bottom-left title on Medium/Wide/Hero tiles
        if (card.Size != StartTileSize.Small)
        {
            _fb.DrawText(card.X + _fb.Sc(12), card.Y + card.H - _fb.Sc(10), appName, _fb.Sc(12.5f), 0, white, card.W - _fb.Sc(24));
        }

        // Crisp presentation border, drag-drop target highlight, or hover border
        Boolean isDropTarget = _dragTileActive && card.IsPinned && card.AppId.Equals(_dragTileHoverAppId, StringComparison.OrdinalIgnoreCase);
        if (isDropTarget)
        {
            _fb.StrokeRect(card.X - 2, card.Y - 2, card.W + 4, card.H + 4, 3, th.Accent);
            _fb.StrokeRect(card.X, card.Y, card.W, card.H, 2, white);
        }
        else if (hov || isDraggedFloating)
        {
            _fb.StrokeRect(card.X, card.Y, card.W, card.H, 2, th.IsDark ? white : FramebufferCanvas.Hex(0x14171F));
        }
        else if (LumosPresentationRegistry.Current.ShowTileBorders)
        {
            _fb.StrokeRect(card.X, card.Y, card.W, card.H, 1, FramebufferCanvas.Rgba(255, 255, 255, 58));
        }

        if (!isDraggedFloating)
        {
            _hits.Add(new DesktopHit(card.X, card.Y, card.W, card.H, "launch_app", card.AppId));

            // Identical corner edit badges to smartphone Start Edit Mode (Right-click on any pinned tile)
            if (_startEditMode && card.IsPinned && !_dragTileActive)
            {
                Boolean isSmall = card.Size == StartTileSize.Small;
                Boolean canResize = _rt.StartLayout.PeekNextResize(card.AppId, out _, out Boolean willGrow, out _, out _);
                Int32 br = isSmall ? _fb.Sc(11.5f) : _fb.Sc(14);
                Int32 inset = isSmall ? _fb.Sc(4) : _fb.Sc(7);
                Int32 leftX = card.X + br + inset;
                Int32 rightX = card.X + card.W - br - inset;
                Int32 topY = card.Y + br + inset;
                Int32 botY = card.Y + card.H - br - inset;
                UInt32 badgeFill = FramebufferCanvas.Hex(0x14171F);
                Single outlineW = _fb.Sc(1.8f);
                Int32 iconSz = isSmall ? _fb.Sc(10) : _fb.Sc(12);

                // Top-right (×): Unpin — identical to mobile
                _fb.FillCircle(rightX, topY, br, badgeFill);
                _fb.CircleOutline(rightX, topY, br, outlineW, white);
                _fb.DrawGlyphCentered(rightX, topY, LumuiDesignTokens.Glyphs.Close, iconSz, 4, white);
                _hits.Add(new DesktopHit(rightX - br, topY - br, br * 2, br * 2, "edit_unpin", card.AppId));

                // Bottom-right (diagonal resize arrow): Resize tile — identical to mobile
                UInt32 resizeFg = canResize ? white : FramebufferCanvas.Rgba(255, 255, 255, 110);
                _fb.FillCircle(rightX, botY, br, badgeFill);
                _fb.CircleOutline(rightX, botY, br, outlineW, resizeFg);
                _fb.DrawDiagonalResizeArrow(rightX, botY, br * 0.38f, pointOutward: canResize && willGrow, MathF.Max(2.2f, _fb.Sc(1.8f)), resizeFg);
                _hits.Add(new DesktopHit(rightX - br, botY - br, br * 2, br * 2, "edit_resize", card.AppId));

                // Top-left (⚙, or bottom-left on Hero): Tile options — identical to mobile
                if (!isSmall)
                {
                    Int32 optY = card.Size == StartTileSize.Hero ? botY : topY;
                    _fb.FillCircle(leftX, optY, br, badgeFill);
                    _fb.CircleOutline(leftX, optY, br, outlineW, white);
                    _fb.DrawGlyphCentered(leftX, optY, LumuiDesignTokens.Glyphs.Gear, iconSz, 4, white);
                    _hits.Add(new DesktopHit(leftX - br, optY - br, br * 2, br * 2, "edit_tile_menu", card.AppId));
                }
            }
        }
    }

    private void RenderFilteredSearchTiles(LiteTheme th, Int32 x, Int32 y, Int32 w, Int32 availH)
    {
        IReadOnlyList<InstalledAppDescriptor> apps = _rt.InstalledApps;
        List<InstalledAppDescriptor> matches = [];
        for (Int32 i = 0; i < apps.Count; i++)
        {
            if (apps[i].Name.Contains(_startSearchQuery, StringComparison.OrdinalIgnoreCase) ||
                LumuiLocale.T(apps[i].Name).Contains(_startSearchQuery, StringComparison.OrdinalIgnoreCase) ||
                apps[i].Id.Contains(_startSearchQuery, StringComparison.OrdinalIgnoreCase))
            {
                matches.Add(apps[i]);
            }
        }

        _fb.DrawText(x, y + _fb.Sc(16), LumuiLocale.T($"Results ({matches.Count})"), _fb.Sc(14), 0, th.Ink2, w);
        Int32 tileW = _fb.Sc(160);
        Int32 tileH = _fb.Sc(160);
        Int32 gap = _fb.Sc(12);
        Int32 cols = Math.Max(1, (w + gap) / (tileW + gap));
        Int32 topY = y + _fb.Sc(34);

        for (Int32 i = 0; i < matches.Count; i++)
        {
            Int32 c = i % cols;
            Int32 r = i / cols;
            Int32 tx = x + (c * (tileW + gap));
            Int32 ty = topY + (r * (tileH + gap));
            if (ty + tileH > y + availH) break;
            DesktopTileCard card = new(matches[i].Id, "Search", tx, ty, tileW, tileH, StartTileSize.Medium, _rt.StartLayout.IsPinned(matches[i].Id));
            _startCards.Add(card);
            RenderDesktopMosaicTile(card, th);
        }
    }

    // -------------------------------------------------------------------------
    // 5. WINDOWS 8-STYLE MULTI-COLUMN ALL APPS VIEW
    // -------------------------------------------------------------------------
    private void RenderDesktopAllApps(LiteTheme th, Int32 barH)
    {
        Int32 w = _fb.Width;
        Int32 h = _fb.Height;
        if (LumosPresentationRegistry.Current.IsAuraDesktop)
        {
            RenderAuraDesktopAllApps(th, barH);
            return;
        }

        Int32 padL = _fb.Sc(54);
        Int32 headerY = barH + _fb.Sc(44);

        _fb.DrawText(padL, headerY + _fb.Sc(34), LumuiLocale.T("Apps"), _fb.Sc(40), 6, th.Ink, _fb.Sc(240));

        // Circled upward arrow -> return to Start (exact same top-right anchor as Start's circled downward arrow!)
        Int32 btnR = _fb.Sc(19);
        Int32 btnCx = w - padL - btnR;
        Int32 btnCy = headerY + _fb.Sc(20);
        DrawDesktopCircleAction(btnCx, btnCy, btnR, LumuiDesignTokens.Glyphs.ArrowUp, "goto_start", th);

        Int32 gridTop = headerY + _fb.Sc(64);
        Int32 rowH = _fb.Sc(54);
        Int32 colW = _fb.Sc(250);
        Int32 colGap = _fb.Sc(20);
        Int32 cols = Math.Max(2, (w - (padL * 2) + colGap) / (colW + colGap));

        IReadOnlyList<InstalledAppDescriptor> all = _rt.InstalledApps;
        List<InstalledAppDescriptor> apps = [];
        for (Int32 i = 0; i < all.Count; i++)
        {
            if (String.IsNullOrWhiteSpace(_startSearchQuery) ||
                all[i].Name.Contains(_startSearchQuery, StringComparison.OrdinalIgnoreCase) ||
                LumuiLocale.T(all[i].Name).Contains(_startSearchQuery, StringComparison.OrdinalIgnoreCase))
            {
                apps.Add(all[i]);
            }
        }

        apps.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(LumuiLocale.T(a.Name), LumuiLocale.T(b.Name)));

        Int32 rowsCount = (apps.Count + cols - 1) / cols;
        Int32 totalH = rowsCount * (rowH + _fb.Sc(8));
        _allAppsMaxScrollY = Math.Max(0, totalH - (h - gridTop - _fb.Sc(24)));
        _allAppsScrollY = Math.Clamp(_allAppsScrollY, 0, _allAppsMaxScrollY);

        _fb.SetClip(0, gridTop, w, h);
        for (Int32 i = 0; i < apps.Count; i++)
        {
            InstalledAppDescriptor app = apps[i];
            Int32 c = i % cols;
            Int32 r = i / cols;
            Int32 ax = padL + (c * (colW + colGap));
            Int32 ay = gridTop + (r * (rowH + _fb.Sc(8))) - _allAppsScrollY;
            if (ay + rowH < gridTop || ay > h) continue;

            Boolean hov = _mouseX >= ax && _mouseX < ax + colW && _mouseY >= ay && _mouseY < ay + rowH;
            if (hov) _fb.FillRect(ax, ay, colW, rowH, th.Surface);

            Int32 iconBox = _fb.Sc(40);
            Int32 iy = ay + ((rowH - iconBox) / 2);
            _fb.FillRect(ax + _fb.Sc(6), iy, iconBox, iconBox, LiteUiPrimitives.BrandColorForApp(app.Id, th.Accent));
            _fb.DrawGlyphCentered(ax + _fb.Sc(6) + (iconBox / 2), iy + (iconBox / 2), LiteUiPrimitives.IconForApp(app.Id), _fb.Sc(17), 3, FramebufferCanvas.Hex(0xFFFFFF));
            _fb.DrawText(ax + _fb.Sc(58), ay + _fb.Sc(32), LumuiLocale.T(app.Name), _fb.Sc(15), 0, th.Ink, colW - _fb.Sc(68));

            _startCards.Add(new DesktopTileCard(app.Id, "AllApps", ax, ay, colW, rowH, StartTileSize.Medium, _rt.StartLayout.IsPinned(app.Id)));
            _hits.Add(new DesktopHit(ax, ay, colW, rowH, "launch_app", app.Id));
        }

        _fb.ResetClip();
    }

    private void RenderAuraDesktopAllApps(LiteTheme th, Int32 barH)
    {
        Int32 w = _fb.Width;
        Int32 h = _fb.Height;
        Boolean glossy = LumosPresentationRegistry.Current.AuraGlossyIcons;

        RgbaImage? customAllWall = _rt.GetDesktopHomeWallpaper(w, h);
        Byte deskDimAlpha = (Byte)(th.IsDark ? 196 : 180);
        if (customAllWall is not null)
        {
            _fb.BlitOpaque(customAllWall, 0, 0);
            _fb.FillRect(0, 0, w, h, th.IsDark ? FramebufferCanvas.Rgba(10, 12, 18, deskDimAlpha) : FramebufferCanvas.Rgba(238, 243, 250, deskDimAlpha));
        }
        else
        {
            LiteUiPrimitives.DrawAuraPrismWallpaper(_fb, 0, 0, w, h, dimAlpha: deskDimAlpha, isDark: th.IsDark);
        }

        Int32 pad = _fb.Sc(42);
        Int32 headerY = barH + _fb.Sc(24);
        _fb.DrawText(pad, headerY + _fb.Sc(24), LumuiLocale.T("All apps"), _fb.Sc(26), 1, th.Ink, _fb.Sc(240));

        IReadOnlyList<InstalledAppDescriptor> all = _rt.InstalledApps;
        List<InstalledAppDescriptor> apps = [];
        for (Int32 i = 0; i < all.Count; i++)
        {
            if (String.IsNullOrWhiteSpace(_startSearchQuery) ||
                all[i].Name.Contains(_startSearchQuery, StringComparison.OrdinalIgnoreCase) ||
                LumuiLocale.T(all[i].Name).Contains(_startSearchQuery, StringComparison.OrdinalIgnoreCase))
            {
                apps.Add(all[i]);
            }
        }

        apps.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(LumuiLocale.T(a.Name), LumuiLocale.T(b.Name)));

        Int32 dockH = _fb.Sc(66);
        Int32 dockY = h - dockH;
        Int32 gridTop = headerY + _fb.Sc(46);
        Int32 gridBot = dockY - _fb.Sc(14);
        Int32 availW = w - (pad * 2);
        Int32 cols = Math.Clamp(availW / _fb.Sc(128), 4, 8);
        Int32 cellW = availW / cols;
        Int32 iconSz = _fb.Sc(60);
        Int32 rowH = iconSz + _fb.Sc(44);
        Int32 rowsCount = Math.Max(1, (apps.Count + cols - 1) / cols);
        _allAppsMaxScrollY = Math.Max(0, (rowsCount * rowH) - (gridBot - gridTop));
        _allAppsScrollY = Math.Clamp(_allAppsScrollY, 0, _allAppsMaxScrollY);

        _fb.SetClip(0, gridTop, w, gridBot);
        for (Int32 i = 0; i < apps.Count; i++)
        {
            InstalledAppDescriptor app = apps[i];
            Int32 c = i % cols;
            Int32 r = i / cols;
            Int32 ax = pad + (c * cellW);
            Int32 ay = gridTop + (r * rowH) - _allAppsScrollY;
            if (ay + rowH < gridTop || ay > gridBot) continue;

            Int32 cx = ax + (cellW / 2);
            Boolean hov = _mouseX >= ax && _mouseX < ax + cellW && _mouseY >= ay && _mouseY < ay + rowH;
            if (hov)
            {
                LiteUiPrimitives.DrawAuraSmokedCard(_fb, ax + _fb.Sc(6), ay, cellW - _fb.Sc(12), rowH - _fb.Sc(6), _fb.Sc(10), alpha: 140, isDark: th.IsDark);
            }

            LiteUiPrimitives.DrawAuraBespokeIcon(_fb, app.Id, cx - (iconSz / 2), ay + _fb.Sc(4), iconSz, glossy);
            String lbl = LumuiLocale.T(app.Name);
            Int32 lw = Math.Min(cellW - _fb.Sc(8), _fb.MeasureText(lbl, _fb.Sc(12), 1));
            _fb.DrawText(cx - (lw / 2), ay + iconSz + _fb.Sc(24), lbl, _fb.Sc(12), 1, th.Ink, cellW - _fb.Sc(8));

            _startCards.Add(new DesktopTileCard(app.Id, "AllApps", ax, ay, cellW, rowH, StartTileSize.Medium, _rt.AuraLayout.ContainsApp(app.Id)));
            _hits.Add(new DesktopHit(ax, ay, cellW, rowH, "launch_app", app.Id));
        }

        _fb.ResetClip();

        LiteUiPrimitives.DrawAuraWaveDock(_fb, 0, dockY, w, dockH, 0, 1, bgDimAlpha: 0, valleyHalfWidth: 0.12f, isDark: th.IsDark);
        _fb.DrawGlyphCentered(w / 2, dockY + (dockH / 2) + _fb.Sc(2), LumuiDesignTokens.Glyphs.House, _fb.Sc(24), 4, th.IsDark ? FramebufferCanvas.Hex(0xFFFFFF) : FramebufferCanvas.Hex(0x18202C));
        _hits.Add(new DesktopHit((w / 2) - _fb.Sc(80), dockY, _fb.Sc(160), dockH, "goto_start"));
    }

    // -------------------------------------------------------------------------
    // 6. FULL-SCREEN LUMOS APP (NO HEADER/CLOSE BAR, NO TASKBAR)
    // -------------------------------------------------------------------------
    private void RenderSingleDesktopApp(LiteTheme th, Int32 barH)
    {
        if (String.IsNullOrEmpty(_activeAppId))
        {
            _mode = DesktopViewMode.Start;
            if (LumosPresentationRegistry.Current.IsAuraDesktop) RenderAuraDesktopStartScreen(th, barH);
            else RenderWindows8StartScreen(th, barH);
            return;
        }

        DesktopAppInstance inst = EnsureAppInstance(_activeAppId);
        Int32 viewH = Math.Max(160, _fb.Height - barH);
        Boolean vec = _fb.IsVectorRecordOnly && _fb.ActiveVectorWriter is not null;
        inst.Canvas.OpenDesktopOffscreen(_fb.Width, viewH, _fb.Scale, shareFontsFrom: _fb, skipBackbufferAlloc: vec);
        inst.Hits.Clear();
        _rt.ClearAppSliderBounds();
        _appVolX = _appVolY = _appVolW = _appVolH = 0;
        _appBrtX = _appBrtY = _appBrtW = _appBrtH = 0;
        if (vec)
        {
            inst.Canvas.BeginVectorRecording(_fb.ActiveVectorWriter!, recordOnly: true, supportsRemoteVideo: _fb.SupportsRemoteVideo, baseOffsetX: 0, baseOffsetY: barH);
            try
            {
                inst.Host.Render(inst.Canvas, inst.Hits, th, overrideBarH: 0, overrideNavH: 0);
            }
            finally
            {
                inst.Canvas.EndVectorRecording();
            }

            CaptureHostedAppSliderBounds(0, barH);
        }
        else
        {
            inst.Host.Render(inst.Canvas, inst.Hits, th, overrideBarH: 0, overrideNavH: 0);
            CaptureHostedAppSliderBounds(0, barH);
            _fb.BlitCanvasOpaque(inst.Canvas, 0, barH);
        }
    }

    private void CaptureHostedAppSliderBounds(Int32 paneX, Int32 paneY)
    {
        (Int32 vx, Int32 vy, Int32 vw, Int32 vh) = _rt.VolumeSliderBounds;
        if (vw > 0 && vh > 0)
        {
            _appVolX = paneX + vx;
            _appVolY = paneY + vy;
            _appVolW = vw;
            _appVolH = vh;
        }

        (Int32 bx, Int32 by, Int32 bw, Int32 bh) = _rt.BrightnessSliderBounds;
        if (bw > 0 && bh > 0)
        {
            _appBrtX = paneX + bx;
            _appBrtY = paneY + by;
            _appBrtW = bw;
            _appBrtH = bh;
        }
    }

    // -------------------------------------------------------------------------
    // 7. 2-APP SIDE-BY-SIDE MULTITASK VIEW (SUPER HOLD / PHONE HOME HOLD!)
    // -------------------------------------------------------------------------
    private void RenderSplitMultitaskView(LiteTheme th, Int32 barH)
    {
        Int32 w = _fb.Width;
        Int32 h = _fb.Height;
        Int32 availH = Math.Max(200, h - barH);
        Int32 divW = _fb.Sc(12);
        Int32 paneHdrH = _fb.Sc(28);
        Int32 panesW = Math.Max(240, w - divW);
        Int32 minPaneW = Math.Min(_fb.Sc(220), Math.Max(80, panesW / 2));
        Int32 leftW = Math.Clamp((Int32)MathF.Round(panesW * _splitRatio), minPaneW, Math.Max(minPaneW, panesW - minPaneW));
        Int32 rightW = panesW - leftW;
        Int32 viewH = Math.Max(140, availH - paneHdrH);

        _splitLeftViewX = 0;
        _splitLeftViewY = barH + paneHdrH;
        _splitLeftViewW = leftW;
        _splitLeftViewH = viewH;

        _splitDivX = leftW;
        _splitDivY = barH;
        _splitDivW = divW;
        _splitDivH = availH;

        _splitRightViewX = leftW + divW;
        _splitRightViewY = barH + paneHdrH;
        _splitRightViewW = rightW;
        _splitRightViewH = viewH;

        Boolean vec = _fb.IsVectorRecordOnly && _fb.ActiveVectorWriter is not null;

        // Left pane
        _appVolX = _appVolY = _appVolW = _appVolH = 0;
        _appBrtX = _appBrtY = _appBrtW = _appBrtH = 0;
        DrawSplitPaneBar(0, _splitLeftAppId, 0, barH, leftW, paneHdrH, _splitFocusedPane == 0, th);
        DesktopAppInstance leftInst = EnsureAppInstance(_splitLeftAppId);
        leftInst.Canvas.OpenDesktopOffscreen(leftW, viewH, _fb.Scale, shareFontsFrom: _fb, skipBackbufferAlloc: vec);
        leftInst.Hits.Clear();
        _rt.ClearAppSliderBounds();
        if (vec)
        {
            leftInst.Canvas.BeginVectorRecording(_fb.ActiveVectorWriter!, recordOnly: true, supportsRemoteVideo: _fb.SupportsRemoteVideo, baseOffsetX: _splitLeftViewX, baseOffsetY: _splitLeftViewY);
            try { leftInst.Host.Render(leftInst.Canvas, leftInst.Hits, th, overrideBarH: 0, overrideNavH: 0); }
            finally { leftInst.Canvas.EndVectorRecording(); }
            CaptureHostedAppSliderBounds(_splitLeftViewX, _splitLeftViewY);
        }
        else
        {
            leftInst.Host.Render(leftInst.Canvas, leftInst.Hits, th, overrideBarH: 0, overrideNavH: 0);
            CaptureHostedAppSliderBounds(_splitLeftViewX, _splitLeftViewY);
            _fb.BlitCanvasOpaque(leftInst.Canvas, _splitLeftViewX, _splitLeftViewY);
        }

        // Right pane
        DrawSplitPaneBar(1, _splitRightAppId, _splitRightViewX, barH, rightW, paneHdrH, _splitFocusedPane == 1, th);
        DesktopAppInstance rightInst = EnsureAppInstance(_splitRightAppId);
        rightInst.Canvas.OpenDesktopOffscreen(rightW, viewH, _fb.Scale, shareFontsFrom: _fb, skipBackbufferAlloc: vec);
        rightInst.Hits.Clear();
        _rt.ClearAppSliderBounds();
        if (vec)
        {
            rightInst.Canvas.BeginVectorRecording(_fb.ActiveVectorWriter!, recordOnly: true, supportsRemoteVideo: _fb.SupportsRemoteVideo, baseOffsetX: _splitRightViewX, baseOffsetY: _splitRightViewY);
            try { rightInst.Host.Render(rightInst.Canvas, rightInst.Hits, th, overrideBarH: 0, overrideNavH: 0); }
            finally { rightInst.Canvas.EndVectorRecording(); }
            CaptureHostedAppSliderBounds(_splitRightViewX, _splitRightViewY);
        }
        else
        {
            rightInst.Host.Render(rightInst.Canvas, rightInst.Hits, th, overrideBarH: 0, overrideNavH: 0);
            CaptureHostedAppSliderBounds(_splitRightViewX, _splitRightViewY);
            _fb.BlitCanvasOpaque(rightInst.Canvas, _splitRightViewX, _splitRightViewY);
        }

        // Center draggable divider bar
        Boolean hovDiv = _draggingSplitDivider || (_mouseX >= _splitDivX - 4 && _mouseX <= _splitDivX + _splitDivW + 4 && _mouseY >= _splitDivY);
        _fb.FillRect(_splitDivX, _splitDivY, _splitDivW, _splitDivH, hovDiv ? th.Accent : th.Surface);
        Int32 gripY = _splitDivY + (_splitDivH / 2) - _fb.Sc(22);
        _fb.FillRect(_splitDivX + (_splitDivW / 2) - 1, gripY, 2, _fb.Sc(44), hovDiv ? FramebufferCanvas.Hex(0xFFFFFF) : th.Ink2);

        // Live resize ratio HUD while dragging divider
        if (_draggingSplitDivider)
        {
            Int32 pctL = (Int32)MathF.Round(_splitDragPreviewRatio * 100);
            String hud = _splitDragPreviewRatio < 0.16f
                ? LumuiLocale.T($"Release to expand {ResolveAppName(_splitRightAppId)}")
                : (_splitDragPreviewRatio > 0.84f ? LumuiLocale.T($"Release to expand {ResolveAppName(_splitLeftAppId)}") : $"{pctL}% · {100 - pctL}%");
            Int32 hw = _fb.MeasureText(hud, _fb.Sc(13), 1) + _fb.Sc(28);
            Int32 hh = _fb.Sc(34);
            Int32 hx = Math.Clamp(_splitDivX - (hw / 2), _fb.Sc(12), Math.Max(_fb.Sc(12), w - hw - _fb.Sc(12)));
            Int32 hy = barH + ((availH - hh) / 2);
            _fb.FillRect(hx, hy, hw, hh, th.Accent);
            _fb.DrawText(hx + _fb.Sc(14), hy + _fb.Sc(22), hud, _fb.Sc(13), 1, FramebufferCanvas.Hex(0xFFFFFF), hw - _fb.Sc(20));
        }

        // Pane App Picker Modal
        if (_splitPickerPane >= 0)
        {
            RenderSplitAppPickerOverlay(th, barH);
        }
    }

    private void DrawSplitPaneBar(Int32 paneIdx, String appId, Int32 x, Int32 y, Int32 w, Int32 h, Boolean focused, LiteTheme th)
    {
        _fb.FillRect(x, y, w, h, focused ? th.Surface : th.Bg);
        _fb.FillRect(x, y + h - 1, w, 1, th.Hairline);
        if (focused) _fb.FillRect(x, y, w, 2, th.Accent);

        Int32 cy = y + (h / 2);
        _fb.DrawGlyphCentered(x + _fb.Sc(14), cy, LiteUiPrimitives.IconForApp(appId), _fb.Sc(11), 3, LiteUiPrimitives.BrandColorForApp(appId, th.Accent));
        String title = ResolveAppName(appId);
        Int32 tw = _fb.MeasureText(title, _fb.Sc(12), focused ? 1 : 0);
        _fb.DrawText(x + _fb.Sc(28), y + _fb.Sc(19), title, _fb.Sc(12), focused ? 1 : 0, focused ? th.Ink : th.Ink2, Math.Max(40, w - _fb.Sc(96)));
        _fb.DrawGlyphCentered(x + _fb.Sc(34) + Math.Min(tw, w - _fb.Sc(96)), cy, LumuiDesignTokens.Glyphs.ChevronDown, _fb.Sc(8.5f), 3, th.Ink2);
        _hits.Add(new DesktopHit(x, y, Math.Max(40, w - _fb.Sc(64)), h, "split_open_picker", Param: paneIdx));

        Int32 btnW = _fb.Sc(30);
        Int32 expX = x + w - btnW;
        Int32 swapX = expX - btnW;
        _fb.DrawGlyphCentered(swapX + (btnW / 2), cy, LumuiDesignTokens.Glyphs.ArrowsLeftRight, _fb.Sc(10), 3, th.Ink2);
        _hits.Add(new DesktopHit(swapX, y, btnW, h, "split_swap"));

        _fb.DrawGlyphCentered(expX + (btnW / 2), cy, LumuiDesignTokens.Glyphs.Expand, _fb.Sc(10), 3, th.Ink2);
        _hits.Add(new DesktopHit(expX, y, btnW, h, "split_expand", Param: paneIdx));
    }

    private void RenderSplitAppPickerOverlay(LiteTheme th, Int32 barH)
    {
        Int32 w = _fb.Width;
        Int32 h = _fb.Height;
        Boolean auraStyle = LumosPresentationRegistry.Current.IsAuraDesktop;
        Boolean glossy = LumosPresentationRegistry.Current.AuraGlossyIcons;
        _fb.FillRect(0, barH, w, h - barH, FramebufferCanvas.Rgba(0, 0, 0, 145));

        Int32 modalW = Math.Min(_fb.Sc(460), w - _fb.Sc(48));
        Int32 modalH = Math.Min(_fb.Sc(480), h - barH - _fb.Sc(64));
        Int32 mx = (w - modalW) / 2;
        Int32 my = barH + ((h - barH - modalH) / 2);

        _hits.Add(new DesktopHit(0, barH, w, h - barH, "dismiss_split_picker"));
        _hits.Add(new DesktopHit(mx, my, modalW, modalH, "split_picker_noop"));

        if (auraStyle)
        {
            LiteUiPrimitives.DrawAuraSmokedCard(_fb, mx, my, modalW, modalH, _fb.Sc(12), alpha: 244, isDark: th.IsDark);
        }
        else
        {
            _fb.FillRect(mx, my, modalW, modalH, th.Bg);
            _fb.StrokeRect(mx, my, modalW, modalH, 2, th.Accent);
        }

        String title = LumuiLocale.T(_splitPickerPane == 0 ? "Choose left app" : "Choose right app");
        _fb.DrawText(mx + _fb.Sc(20), my + _fb.Sc(30), title, _fb.Sc(18), 1, th.Ink, modalW - _fb.Sc(40));

        Int32 listTop = my + _fb.Sc(48);
        Int32 listH = modalH - _fb.Sc(58);
        _fb.SetClip(mx, listTop, mx + modalW, listTop + listH);
        IReadOnlyList<InstalledAppDescriptor> apps = _rt.InstalledApps;
        Int32 rowH = _fb.Sc(44);
        Int32 ry = listTop - _splitPickerScrollPx;
        for (Int32 i = 0; i < apps.Count; i++)
        {
            if (apps[i].Id.Equals("camera", StringComparison.OrdinalIgnoreCase)) continue;
            if (ry + rowH >= listTop && ry <= listTop + listH)
            {
                Boolean hov = _mouseX >= mx + _fb.Sc(10) && _mouseX < mx + modalW - _fb.Sc(10) && _mouseY >= ry && _mouseY < ry + rowH;
                if (hov)
                {
                    if (auraStyle) _fb.FillRoundedRect(mx + _fb.Sc(10), ry, modalW - _fb.Sc(20), rowH, _fb.Sc(8), th.Surface);
                    else _fb.FillRect(mx + _fb.Sc(10), ry, modalW - _fb.Sc(20), rowH, th.Surface);
                }

                if (auraStyle)
                {
                    LiteUiPrimitives.DrawAuraBespokeIcon(_fb, apps[i].Id, mx + _fb.Sc(18), ry + _fb.Sc(8), _fb.Sc(28), glossy);
                }
                else
                {
                    _fb.FillRect(mx + _fb.Sc(18), ry + _fb.Sc(8), _fb.Sc(28), _fb.Sc(28), LiteUiPrimitives.BrandColorForApp(apps[i].Id, th.Accent));
                    _fb.DrawGlyphCentered(mx + _fb.Sc(32), ry + _fb.Sc(22), LiteUiPrimitives.IconForApp(apps[i].Id), _fb.Sc(12), 3, FramebufferCanvas.Hex(0xFFFFFF));
                }

                _fb.DrawText(mx + _fb.Sc(58), ry + _fb.Sc(27), LumuiLocale.T(apps[i].Name), _fb.Sc(14), 0, th.Ink, modalW - _fb.Sc(76));
                _hits.Add(new DesktopHit(mx + _fb.Sc(10), ry, modalW - _fb.Sc(20), rowH, "split_pick_app", apps[i].Id));
            }

            ry += rowH;
        }

        _fb.ResetClip();
    }

    private void RenderDesktopContextMenu(LiteTheme th)
    {
        if (String.IsNullOrEmpty(_contextMenuAppId)) return;
        Int32 mw = _fb.Sc(210);
        Int32 itemH = _fb.Sc(40);
        List<(String Act, String Label)> items = [("ctx_open", "Open"), ("ctx_split", "Open side by side")];
        if (_contextMenuAppId.Equals("photos", StringComparison.OrdinalIgnoreCase) ||
            _contextMenuAppId.Equals("calendar", StringComparison.OrdinalIgnoreCase))
        {
            items.Add(("ctx_copy_image", "Copy image"));
        }

        if (_contextMenuIsPinned)
        {
            items.Add(("ctx_resize", "Resize tile"));
            items.Add(("ctx_pin_toggle", "Unpin from Start"));
        }
        else
        {
            items.Add(("ctx_pin_toggle", "Pin to Start"));
        }

        Int32 mh = items.Count * itemH;
        _fb.FillRect(_contextMenuX, _contextMenuY, mw, mh, th.IsDark ? FramebufferCanvas.Hex(0x1E222C) : FramebufferCanvas.Hex(0xFFFFFF));
        _fb.StrokeRect(_contextMenuX, _contextMenuY, mw, mh, 1, th.Accent);

        for (Int32 i = 0; i < items.Count; i++)
        {
            Int32 iy = _contextMenuY + (i * itemH);
            Boolean hov = _mouseX >= _contextMenuX && _mouseX < _contextMenuX + mw && _mouseY >= iy && _mouseY < iy + itemH;
            if (hov) _fb.FillRect(_contextMenuX + 1, iy + 1, mw - 2, itemH - 2, th.Accent);
            _fb.DrawText(_contextMenuX + _fb.Sc(14), iy + _fb.Sc(25), LumuiLocale.T(items[i].Label), _fb.Sc(13), 0, hov ? FramebufferCanvas.Hex(0xFFFFFF) : th.Ink, mw - _fb.Sc(24));
            _hits.Add(new DesktopHit(_contextMenuX, iy, mw, itemH, items[i].Act, _contextMenuAppId));
        }
    }

    private void RenderAppContextMenu(LiteTheme th)
    {
        IReadOnlyList<LumosContextMenuItem>? items = _appContextItems;
        if (items is null || items.Count == 0) return;

        Int32 mw = _fb.Sc(216);
        Int32 itemH = _fb.Sc(40);
        Int32 mh = items.Count * itemH;
        _fb.FillRect(_appContextX, _appContextY, mw, mh, th.IsDark ? FramebufferCanvas.Hex(0x1E222C) : FramebufferCanvas.Hex(0xFFFFFF));
        _fb.StrokeRect(_appContextX, _appContextY, mw, mh, 1, th.Accent);

        for (Int32 i = 0; i < items.Count; i++)
        {
            LumosContextMenuItem item = items[i];
            Int32 iy = _appContextY + (i * itemH);
            Boolean hov = _mouseX >= _appContextX && _mouseX < _appContextX + mw && _mouseY >= iy && _mouseY < iy + itemH;
            if (hov) _fb.FillRect(_appContextX + 1, iy + 1, mw - 2, itemH - 2, item.IsDanger ? th.Danger : th.Accent);
            UInt32 fg = hov ? FramebufferCanvas.Hex(0xFFFFFF) : (item.IsDanger ? th.Danger : th.Ink);
            Int32 textX = _appContextX + _fb.Sc(14);
            if (item.Glyph != 0)
            {
                _fb.DrawGlyphCentered(_appContextX + _fb.Sc(22), iy + (itemH / 2), item.Glyph, _fb.Sc(12.5f), 3, fg);
                textX = _appContextX + _fb.Sc(38);
            }

            _fb.DrawText(textX, iy + _fb.Sc(25), LumuiLocale.T(item.Label), _fb.Sc(13), 0, fg, mw - (textX - _appContextX) - _fb.Sc(12));
            _hits.Add(new DesktopHit(_appContextX, iy, mw, itemH, "app_ctx_item", item.Id));
        }
    }

    private void DrawDesktopCircleAction(Int32 cx, Int32 cy, Int32 r, Int32 glyph, String action, LiteTheme th)
    {
        Boolean hov = ((_mouseX - cx) * (_mouseX - cx)) + ((_mouseY - cy) * (_mouseY - cy)) <= (r * r);
        if (hov)
        {
            _fb.FillCircle(cx, cy, r, th.Accent);
        }
        else
        {
            _fb.FillCircle(cx, cy, r, th.Bg);
            _fb.CircleOutline(cx, cy, r, Math.Max(2, _fb.Sc(1.8f)), th.Ink2);
        }

        _fb.DrawGlyphCentered(cx, cy, glyph, _fb.Sc(14), 3, hov ? FramebufferCanvas.Hex(0xFFFFFF) : th.Ink);
        _hits.Add(new DesktopHit(cx - r, cy - r, r * 2, r * 2, action));
    }

    private String ResolveAppName(String appId)
    {
        IReadOnlyList<InstalledAppDescriptor> apps = _rt.InstalledApps;
        for (Int32 i = 0; i < apps.Count; i++)
        {
            if (apps[i].Id.Equals(appId, StringComparison.OrdinalIgnoreCase))
            {
                return LumuiLocale.T(apps[i].Name);
            }
        }

        if (appId.Length == 0) return "LUMOS";
        return LumuiLocale.T(Char.ToUpperInvariant(appId[0]) + appId[1..]);
    }

    public void Dispose()
    {
        LumosClipboardStore.LocalChanged -= OnLocalClipboardChanged;
        CloseAllOpenApps();
        _fbOutput.Dispose();
        _usbOutput.Dispose();
        _fb.Dispose();
    }
}
