namespace LUMOS.Shell;

/// <summary>
/// Clean OS application host decoupling LUMOS Shell &amp; Split-Screen from individual app implementations.
/// Hosts either the built-in OS Settings app or any external ILumosApp registered in LumosAppRegistry.
/// </summary>
internal sealed class StandaloneAppHost : IDisposable
{
    private readonly String _appId;
    private readonly LiteShellRuntime _rt;
    private readonly LumosSettingsApp? _settings;
    private readonly ILumosApp? _app;

    public StandaloneAppHost(String appId, LiteShellRuntime rt)
    {
        _appId = appId.ToLowerInvariant();
        _rt = rt;
        if (_appId == "settings")
        {
            _settings = new LumosSettingsApp(rt);
        }
        else
        {
            _app = LumosAppRegistry.TryCreate(_appId, rt.AppContext, rt.InitialAppSubArg);
        }
    }

    public String AppId => _appId;

    public Boolean IsCapturingDrag =>
        (_settings is not null && _settings.IsCapturingDrag) ||
        (_app is not null && _app.IsCapturingDrag);

    public Boolean PreferDarkStatusBar => _app is not null && _app.PreferDarkStatusBar;

    public Boolean NeedsPeriodicTick =>
        (_settings is not null && _settings.NeedsPeriodicTick) ||
        (_app is not null && _app.NeedsPeriodicTick);

    public Boolean ConsumeAsyncDirty() => _app is not null && _app.ConsumeAsyncDirty();

    public String? DumpBrowserSummary() => _app?.DumpDiagnosticSummary();

    public void OnHardwareCameraFocus() => _app?.OnHardwareCameraFocus();

    public void OnHardwareCameraShutter() => _app?.OnHardwareCameraShutter();

    public void Tick() => _app?.Tick();

    public Boolean OnHardwareBack()
    {
        if (_settings is not null) return _settings.OnHardwareBack();
        if (_app is not null) return _app.OnHardwareBack();
        return false;
    }

    public void OnVerticalScroll(Int32 deltaY)
    {
        if (_settings is not null) { _settings.OnVerticalScroll(deltaY); return; }
        _app?.OnVerticalScroll(deltaY);
    }

    public void OnHorizontalScroll(Int32 deltaX)
    {
        _app?.OnHorizontalScroll(deltaX);
    }

    public Boolean OnHorizontalSwipe(Int32 dx) => _app is not null && _app.OnHorizontalSwipe(dx);

    public Boolean TryBeginPointerDown(Int32 x, Int32 y) =>
        (_settings is not null && _settings.TryBeginPointerDown(x, y)) ||
        (_app is not null && _app.TryBeginPointerDown(x, y));

    public Boolean TryDragMove(Int32 x, Int32 y, Int32 dx, Int32 dy) =>
        (_settings is not null && _settings.TryDragMove(x, y, dx, dy)) ||
        (_app is not null && _app.TryDragMove(x, y, dx, dy));

    public Boolean TryDragEnd(Int32 x, Int32 y) =>
        (_settings is not null && _settings.TryDragEnd(x, y)) ||
        (_app is not null && _app.TryDragEnd(x, y));

    public Boolean TryHandleLongPress(Int32 x, Int32 y) =>
        (_settings is not null && _settings.TryHandleLongPress(x, y)) ||
        (_app is not null && _app.TryHandleLongPress(x, y));

    public IReadOnlyList<LumosContextMenuItem>? GetContextMenuAt(Int32 x, Int32 y) =>
        _app?.GetContextMenuAt(x, y);

    public Boolean HandleContextMenuAction(String actionId, Int32 x, Int32 y) =>
        _app is not null && _app.HandleContextMenuAction(actionId, x, y);

    public Boolean TryCopySelection() => _app is not null && _app.TryCopySelection();

    public Boolean TryCutSelection() => _app is not null && _app.TryCutSelection();

    public Boolean TryPasteClipboard() => _app is not null && _app.TryPasteClipboard();

    public void Render(FramebufferCanvas fb, List<HitBox> hits, LiteTheme th, Int32? overrideBarH = null, Int32? overrideNavH = null)
    {
        Int32 barH = overrideBarH ?? LumuiChrome.StatusBarHeight(fb);
        Int32 navH = overrideNavH ?? _rt.NavBarHeight;

        if (_settings is not null)
        {
            fb.FillRect(0, 0, fb.Width, fb.Height, th.Bg);
            _settings.Render(fb, hits, th, barH, navH);
            return;
        }

        if (_app is not null)
        {
            if (!_app.PreferDarkStatusBar)
            {
                fb.FillRect(0, 0, fb.Width, fb.Height, th.Bg);
            }
            _app.Render(fb, hits, th, barH, navH);
            return;
        }

        fb.FillRect(0, 0, fb.Width, fb.Height, th.Bg);
        Int32 y = LumuiChrome.DrawPageHeader(fb, hits, th, barH, "APP", _appId);
        LumuiChrome.DrawEmptyState(fb, hits, th, y, fb.Height - navH, LUMOS.UI.LumuiDesignTokens.Glyphs.Warning, $"App '{_appId}' is not installed");
    }

    public Boolean HandleAction(HitBox hit, Int32 tapX = 0, Int32 tapY = 0)
    {
        if (_settings is not null) return _settings.HandleAction(hit);
        if (_app is not null) return _app.HandleAction(hit, tapX, tapY);
        return false;
    }

    public void Dispose()
    {
        _settings?.Dispose();
        _app?.Dispose();
    }
}
