using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using LUMOS.Sdk;
using LUMOS.Core;

namespace LUMOS.Shell;

/// <summary>
/// Pure .NET 11 NativeAOT controller for the real ARMv7 Chromium 150 + Xvfb engine.
/// Launches Chromium on a shared-memory Xvfb screen (/tmp/lumos-x/Xvfb_screen0), composites raw
/// uncompressed XWD pixels directly via zero-copy mmap + SIMD triple-buffering with zero per-frame
/// heap allocations, and drives navigation, touch/click, coalesced wheel scrolling, keyboard text
/// entry, auto-input focus detection, target="_blank" popup tabs, real multi-tab switching, Find in Page,
/// JS dialogs, downloads, dark web pages, history, clear-browsing-data, and crash recovery over CDP.
/// </summary>
internal sealed class LumosChromiumEngine : ILumosWebEngine
{
    public const Int32 DefaultPort = 9222;
    public const String DefaultXvfbFile = "/tmp/lumos-x/Xvfb_screen0";
    public const String LauncherPath = "/opt/wpo/bin/wpo-chromium-start";
    public const String StopperPath = "/opt/wpo/bin/wpo-chromium-stop";
    public const String DownloadsDir = "/data/lumos/Downloads";
    private const String StartupDprFile = "/tmp/lumos-chromium.dpr";
    private Single _startupWindowDpr = 2.025f;

    private static readonly HttpClient LocalHttp = new() { Timeout = TimeSpan.FromSeconds(5) };

    private readonly Int32 _port;
    private readonly Object _frameLock = new();
    private readonly Object _sendLock = new();
    private readonly Object _scrollLock = new();
    private readonly CancellationTokenSource _cts = new();

    private ClientWebSocket? _ws;
    private Int32 _nextCmdId = 1;
    private Int32 _windowId = -1;
    private volatile Boolean _intentionalSwitch;
    private volatile Boolean _recovering;

    // Pending CDP request completions (cmdId -> TCS of raw JSON result element string)
    private readonly Dictionary<Int32, TaskCompletionSource<String?>> _pending = [];

    // Coalesced zero-flood scroll state
    private Double _scrollAccDx;
    private Double _scrollAccDy;
    private Int32 _scrollPhysX;
    private Int32 _scrollPhysY;
    private Boolean _scrollPumpActive;

    // Live zero-copy mmap Xvfb shared-memory reader state + triple-buffered zero-alloc frames
    private Int32 _xvfbFd = -1;
    private IntPtr _xvfbMap = IntPtr.Zero;
    private UIntPtr _xvfbMapLen;
    private Int64 _xvfbPixelOffset;
    private Int32 _xvfbWidth;
    private Int32 _xvfbHeight;
    private Int32 _xvfbStride;
    private Boolean _xvfbSwapRb;
    private readonly RgbaImage?[] _frameRing = new RgbaImage?[3];
    private Int32 _frameRingWriteIdx;
    private RgbaImage? _latestFrame;
    private UInt64 _lastFrameHash;
    private Int64 _lastInteractionMs;

    // Viewport, emulation & navigation state
    private volatile Int32 _vpW = 1080;
    private volatile Int32 _vpH = 1732;
    private Single _dpr = 2.70f;
    private Boolean _desktopMode;
    private Boolean _darkWebMode;
    private Boolean _disposed;
    private Boolean _frameLoopStarted;
    private String _lastCommittedUrl = String.Empty;
    private BrowserJsDialog? _pendingDialog;
    private BrowserSelectionInfo? _activeSelection;

    private volatile Boolean _isReady;
    private volatile Boolean _isStarting;
    private volatile Boolean _isLoading;
    private volatile Int32 _loadProgressPct;
    private volatile Boolean _canGoBack;
    private volatile Boolean _canGoForward;
    private volatile Boolean _editableFocused;
    private volatile Boolean _dirty;
    private UInt32 _frameSeq;
    private volatile Int32 _findMatchCount;
    private volatile Int32 _findActiveIndex;

    public Boolean IsReady { get => _isReady; private set => _isReady = value; }
    public Boolean IsStarting { get => _isStarting; private set => _isStarting = value; }
    public Boolean IsLoading { get => _isLoading; private set => _isLoading = value; }
    public Int32 LoadProgressPct { get => _loadProgressPct; private set => _loadProgressPct = value; }
    public Boolean CanGoBack { get => _canGoBack; private set => _canGoBack = value; }
    public Boolean CanGoForward { get => _canGoForward; private set => _canGoForward = value; }
    public Boolean EditableFocused { get => _editableFocused; private set => _editableFocused = value; }
    public Boolean Dirty { get => _dirty; set => _dirty = value; }
    public UInt32 FrameSequence => Volatile.Read(ref _frameSeq);
    public Int32 FindMatchCount { get => _findMatchCount; private set => _findMatchCount = value; }
    public Int32 FindActiveIndex { get => _findActiveIndex; private set => _findActiveIndex = value; }

    public String CurrentUrl { get; private set; } = "https://www.google.nl";
    public String CurrentTitle { get; private set; } = "Google";
    public String StatusMessage { get; private set; } = "Starting Chromium...";
    public String ErrorMessage { get; private set; } = String.Empty;
    public String ActiveTargetId { get; private set; } = String.Empty;
    public String EngineLabel => "Chromium 150 (Xvfb)";
    public List<ChromiumTabInfo> Tabs { get; } = [];

    public BrowserJsDialog? PendingDialog => Volatile.Read(ref _pendingDialog);
    public BrowserSelectionInfo? ActiveSelection => Volatile.Read(ref _activeSelection);
    public Boolean DesktopMode => _desktopMode;
    public Boolean DarkWebMode => _darkWebMode;

    /// <summary>
    /// On 1080p+ software-raster displays, renders Chromium at 0.75x (810x1299 = 2.025x crisp HiDPI),
    /// cutting CPU Skia rasterization & Xvfb bandwidth by 44% (nearly 2x faster scrolling!).
    /// On 480x800 / 720p displays (e.g. Lumia 520), renders natively at 1.0x.
    /// </summary>
    internal static Single ComputeRenderScale(Int32 vpW) => vpW >= 900 ? 0.75f : 1.0f;

    public Action<String, String>? OnPageVisited { get; set; }
    public Action<String>? OnDownloadCompleted { get; set; }

    public static Boolean IsRuntimeInstalled()
    {
        return File.Exists(LauncherPath) &&
               (File.Exists("/data/wpo-chromium.squashfs") || File.Exists("/opt/chromium/usr/lib/chromium/chromium"));
    }

    public LumosChromiumEngine(Int32 port = DefaultPort)
    {
        _port = port;
    }

    public void Start(String initialUrl, Int32 vpW, Int32 vpH, Single dpr)
    {
        _vpW = Math.Clamp(vpW, 240, 1920);
        _vpH = Math.Clamp(vpH, 160, 1920);
        _dpr = Math.Clamp(dpr, 1.0f, 4.5f);
        CurrentUrl = initialUrl;
        IsStarting = true;
        IsLoading = true;
        LoadProgressPct = 10;
        ErrorMessage = String.Empty;
        StatusMessage = "Starting browser engine...";
        Dirty = true;

        _ = Task.Run(() => BootstrapLoopAsync(initialUrl, _cts.Token), _cts.Token);
    }

    public RgbaImage? GetLatestFrame()
    {
        lock (_frameLock)
        {
            return _latestFrame;
        }
    }

    public RgbaImage? CaptureTabThumbnail(Int32 dstW, Int32 dstH)
    {
        RgbaImage? src = GetLatestFrame();
        if (src is null || src.Width <= 0 || src.Height <= 0 || dstW <= 8 || dstH <= 8)
        {
            return null;
        }

        Int32 sampleH = Math.Min(src.Height, Math.Max(1, (Int32)Math.Round(src.Width * ((Double)dstH / dstW))));
        UInt32[] dst = new UInt32[dstW * dstH];
        for (Int32 y = 0; y < dstH; y++)
        {
            Int32 sy = (y * sampleH) / dstH;
            Int32 sRow = sy * src.Width;
            Int32 dRow = y * dstW;
            for (Int32 x = 0; x < dstW; x++)
            {
                Int32 sx = (x * src.Width) / dstW;
                dst[dRow + x] = src.Pixels[sRow + sx] | 0xFF000000U;
            }
        }

        return new RgbaImage(dstW, dstH, dst);
    }

    public Boolean ConsumeDirty()
    {
        if (!Dirty) return false;
        Dirty = false;
        return true;
    }

    private async Task BootstrapLoopAsync(String initialUrl, CancellationToken token)
    {
        try
        {
            if (!IsRuntimeInstalled())
            {
                ErrorMessage = "Chromium runtime (/data/wpo-chromium.squashfs) is not installed on this device.";
                IsStarting = false;
                IsLoading = false;
                Dirty = true;
                return;
            }

            try { Directory.CreateDirectory(DownloadsDir); } catch { }

            Boolean alive = await CheckDevToolsAliveAsync(token).ConfigureAwait(false);
            Single rScale = ComputeRenderScale(_vpW);
            Single desiredStartDpr = Math.Clamp(_dpr * rScale, 1.0f, 3.0f);
            if (alive)
            {
                try
                {
                    if (File.Exists(StartupDprFile) &&
                        Single.TryParse(File.ReadAllText(StartupDprFile).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out Single savedDpr) &&
                        savedDpr >= 0.8f && savedDpr <= 4.0f)
                    {
                        _startupWindowDpr = savedDpr;
                    }
                    else
                    {
                        _startupWindowDpr = desiredStartDpr;
                    }
                }
                catch
                {
                    _startupWindowDpr = desiredStartDpr;
                }
            }
            else
            {
                _startupWindowDpr = desiredStartDpr;
                Int32 winDipW = Math.Max(240, (Int32)MathF.Ceiling((_vpW * rScale) / _startupWindowDpr));
                Int32 winDipH = Math.Max(200, (Int32)MathF.Ceiling((_vpH * rScale) / _startupWindowDpr));
                StatusMessage = "Launching Chromium...";
                Dirty = true;

                ProcessStartInfo psi = new()
                {
                    FileName = "/bin/sh",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                psi.ArgumentList.Add(LauncherPath);
                psi.ArgumentList.Add(_port.ToString(CultureInfo.InvariantCulture));
                psi.ArgumentList.Add(initialUrl);
                psi.ArgumentList.Add(winDipW.ToString(CultureInfo.InvariantCulture));
                psi.ArgumentList.Add(winDipH.ToString(CultureInfo.InvariantCulture));
                psi.ArgumentList.Add(_startupWindowDpr.ToString("0.000", CultureInfo.InvariantCulture));

                using Process? proc = Process.Start(psi);
                if (proc is not null)
                {
                    await proc.WaitForExitAsync(token).ConfigureAwait(false);
                }
            }

            StatusMessage = "Connecting to browser...";
            Dirty = true;
            Boolean connected = false;
            for (Int32 attempt = 0; attempt < 200 && !token.IsCancellationRequested; attempt++)
            {
                if (await RefreshTabsAndConnectAsync(preferTargetId: null, token).ConfigureAwait(false))
                {
                    connected = true;
                    break;
                }

                await Task.Delay(250, token).ConfigureAwait(false);
            }

            if (!connected)
            {
                ErrorMessage = "Browser engine did not respond on DevTools port 9222. Tap Retry to restart.";
                IsStarting = false;
                IsLoading = false;
                Dirty = true;
                return;
            }

            if (!String.IsNullOrWhiteSpace(initialUrl) &&
                !UrlsEquivalent(CurrentUrl, initialUrl))
            {
                _ = SendCommandAsync("Page.navigate", w => w.WriteString("url", initialUrl));
            }

            await ApplyViewportMetricsAsync().ConfigureAwait(false);
            await RefreshNavigationHistoryAsync().ConfigureAwait(false);

            IsReady = true;
            IsStarting = false;
            Dirty = true;

            if (!_frameLoopStarted)
            {
                _frameLoopStarted = true;
                _ = Task.Run(() => FrameCaptureLoopAsync(token), token);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Browser startup error: {ex.Message}";
            IsStarting = false;
            IsLoading = false;
            Dirty = true;
        }
    }

    private static String EscapeJsString(String s)
    {
        StringBuilder sb = new(s.Length + 4);
        sb.Append('"');
        for (Int32 i = 0; i < s.Length; i++)
        {
            Char c = s[i];
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '<': sb.Append("\\u003C"); break;
                case '>': sb.Append("\\u003E"); break;
                default:
                    if (c < 0x20) sb.Append($"\\u{(Int32)c:x4}");
                    else sb.Append(c);
                    break;
            }
        }

        sb.Append('"');
        return sb.ToString();
    }

    private static Boolean UrlsEquivalent(String a, String b)
    {
        return String.Equals(a.TrimEnd('/'), b.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
    }

    private async Task<Boolean> CheckDevToolsAliveAsync(CancellationToken token)
    {
        try
        {
            using HttpResponseMessage resp = await LocalHttp.GetAsync($"http://127.0.0.1:{_port}/json/version", token).ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    private async Task<Boolean> RefreshTabsAndConnectAsync(String? preferTargetId, CancellationToken token)
    {
        List<ChromiumTabInfo> found = await FetchTabsAsync(token).ConfigureAwait(false);
        if (found.Count == 0) return false;

        lock (Tabs)
        {
            Tabs.Clear();
            Tabs.AddRange(found);
        }

        ChromiumTabInfo? target = null;
        if (!String.IsNullOrEmpty(preferTargetId))
        {
            for (Int32 i = 0; i < found.Count; i++)
            {
                if (found[i].Id == preferTargetId)
                {
                    target = found[i];
                    break;
                }
            }
        }

        target ??= found[0];
        if (String.IsNullOrEmpty(target.WebSocketUrl)) return false;

        if (_ws is not null && _ws.State == WebSocketState.Open && ActiveTargetId == target.Id)
        {
            return true;
        }

        await ConnectWebSocketAsync(target, token).ConfigureAwait(false);
        return _ws is not null && _ws.State == WebSocketState.Open;
    }

    private async Task<List<ChromiumTabInfo>> FetchTabsAsync(CancellationToken token)
    {
        List<ChromiumTabInfo> list = [];
        try
        {
            String json = await LocalHttp.GetStringAsync($"http://127.0.0.1:{_port}/json/list", token).ConfigureAwait(false);
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;

            foreach (JsonElement item in doc.RootElement.EnumerateArray())
            {
                String type = item.TryGetProperty("type", out JsonElement tp) ? (tp.GetString() ?? String.Empty) : String.Empty;
                if (!type.Equals("page", StringComparison.OrdinalIgnoreCase)) continue;
                String id = item.TryGetProperty("id", out JsonElement idE) ? (idE.GetString() ?? String.Empty) : String.Empty;
                String title = item.TryGetProperty("title", out JsonElement tiE) ? (tiE.GetString() ?? String.Empty) : String.Empty;
                String url = item.TryGetProperty("url", out JsonElement uE) ? (uE.GetString() ?? String.Empty) : String.Empty;
                String wsUrl = item.TryGetProperty("webSocketDebuggerUrl", out JsonElement wE) ? (wE.GetString() ?? String.Empty) : String.Empty;
                if (String.IsNullOrEmpty(id)) continue;
                if (url.StartsWith("devtools://", StringComparison.OrdinalIgnoreCase)) continue;
                list.Add(new ChromiumTabInfo(id, String.IsNullOrWhiteSpace(title) ? url : title, url, wsUrl));
            }
        }
        catch
        {
            // Chromium still booting or transient HTTP busy.
        }

        return list;
    }

    private async Task ConnectWebSocketAsync(ChromiumTabInfo target, CancellationToken token)
    {
        _intentionalSwitch = true;
        ClientWebSocket? prev = _ws;
        _ws = null;
        if (prev is not null)
        {
            try { prev.Dispose(); } catch { }
        }

        FailAllPending();

        ClientWebSocket sock = new();
        sock.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
        await sock.ConnectAsync(new Uri(target.WebSocketUrl), token).ConfigureAwait(false);
        _ws = sock;
        _intentionalSwitch = false;
        ActiveTargetId = target.Id;
        CurrentUrl = target.Url;
        CurrentTitle = target.Title;
        _windowId = -1;
        Volatile.Write(ref _pendingDialog, null);
        FindMatchCount = 0;
        FindActiveIndex = 0;
        Volatile.Write(ref _activeSelection, null);

        _ = Task.Run(() => ReceiveLoopAsync(sock, token), token);

        await SendCommandAsync("Page.enable", null).ConfigureAwait(false);
        await SendCommandAsync("Runtime.enable", null).ConfigureAwait(false);
        await SendCommandAsync("Target.setDiscoverTargets", w => w.WriteBoolean("discover", true)).ConfigureAwait(false);
        await SendCommandAsync("Browser.setDownloadBehavior", w =>
        {
            w.WriteString("behavior", "allow");
            w.WriteString("downloadPath", DownloadsDir);
            w.WriteBoolean("eventsEnabled", true);
        }).ConfigureAwait(false);

        if (_darkWebMode)
        {
            await SendCommandAsync("Emulation.setAutoDarkModeOverride", w => w.WriteBoolean("enabled", true)).ConfigureAwait(false);
        }

        if (_desktopMode)
        {
            await SendCommandAsync("Emulation.setUserAgentOverride", w =>
                w.WriteString("userAgent", "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36")).ConfigureAwait(false);
        }

        String? winJson = await SendCommandAsync("Browser.getWindowForTarget", w => w.WriteString("targetId", target.Id)).ConfigureAwait(false);
        if (!String.IsNullOrEmpty(winJson))
        {
            try
            {
                using JsonDocument wd = JsonDocument.Parse(winJson);
                if (wd.RootElement.TryGetProperty("windowId", out JsonElement widE) && widE.TryGetInt32(out Int32 wid))
                {
                    _windowId = wid;
                }
            }
            catch { }
        }
    }

    private void FailAllPending()
    {
        lock (_pending)
        {
            foreach (TaskCompletionSource<String?> tcs in _pending.Values)
            {
                tcs.TrySetResult(null);
            }

            _pending.Clear();
        }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket sock, CancellationToken token)
    {
        Byte[] buf = new Byte[65536];
        using MemoryStream ms = new();
        try
        {
            while (sock.State == WebSocketState.Open && !token.IsCancellationRequested)
            {
                ms.SetLength(0);
                WebSocketReceiveResult res;
                do
                {
                    res = await sock.ReceiveAsync(new ArraySegment<Byte>(buf), token).ConfigureAwait(false);
                    if (res.MessageType == WebSocketMessageType.Close) break;
                    ms.Write(buf, 0, res.Count);
                }
                while (!res.EndOfMessage && ms.Length < 4 * 1024 * 1024);

                if (res.MessageType == WebSocketMessageType.Close) break;
                if (res.MessageType != WebSocketMessageType.Text || ms.Length == 0) continue;
                String payload = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (Int32)ms.Length);
                HandleCdpMessage(payload);
            }
        }
        catch
        {
            // Socket closed on tab switch, crash, or shutdown.
        }

        if (!_disposed && !token.IsCancellationRequested && !_intentionalSwitch && ReferenceEquals(_ws, sock))
        {
            _ = Task.Run(() => RecoverConnectionAsync(token), token);
        }
    }

    private async Task RecoverConnectionAsync(CancellationToken token)
    {
        if (_recovering || _disposed) return;
        _recovering = true;
        try
        {
            await Task.Delay(300, token).ConfigureAwait(false);
            if (await CheckDevToolsAliveAsync(token).ConfigureAwait(false))
            {
                if (await RefreshTabsAndConnectAsync(ActiveTargetId, token).ConfigureAwait(false))
                {
                    await ApplyViewportMetricsAsync().ConfigureAwait(false);
                    await RefreshNavigationHistoryAsync().ConfigureAwait(false);
                    IsReady = true;
                    ErrorMessage = String.Empty;
                    Dirty = true;
                    return;
                }
            }

            // Chromium process died (e.g. OOM) — relaunch cleanly on CurrentUrl!
            IsReady = false;
            IsStarting = true;
            StatusMessage = "Restarting browser engine...";
            Dirty = true;
            CloseXvfbHandle();
            await BootstrapLoopAsync(String.IsNullOrWhiteSpace(CurrentUrl) ? "https://www.google.nl" : CurrentUrl, token).ConfigureAwait(false);
        }
        catch { }
        finally
        {
            _recovering = false;
        }
    }

    private void HandleCdpMessage(String json)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;

            if (root.TryGetProperty("id", out JsonElement idE) && idE.TryGetInt32(out Int32 cmdId))
            {
                TaskCompletionSource<String?>? tcs = null;
                lock (_pending)
                {
                    if (_pending.TryGetValue(cmdId, out tcs))
                    {
                        _pending.Remove(cmdId);
                    }
                }

                if (tcs is not null)
                {
                    String? resText = root.TryGetProperty("result", out JsonElement rE) ? rE.GetRawText() : null;
                    tcs.TrySetResult(resText);
                }

                return;
            }

            if (!root.TryGetProperty("method", out JsonElement mE)) return;
            String method = mE.GetString() ?? String.Empty;
            Boolean hasParams = root.TryGetProperty("params", out JsonElement prm);

            if (method == "Page.frameStartedLoading")
            {
                IsLoading = true;
                LoadProgressPct = Math.Max(LoadProgressPct, 18);
                Dirty = true;
            }
            else if (method == "Page.domContentEventFired")
            {
                if (IsLoading) LoadProgressPct = Math.Max(LoadProgressPct, 74);
                Dirty = true;
            }
            else if (method is "Page.frameStoppedLoading" or "Page.loadEventFired")
            {
                IsLoading = false;
                LoadProgressPct = 100;
                Dirty = true;
                _ = Task.Run(async () =>
                {
                    await RefreshNavigationHistoryAsync().ConfigureAwait(false);
                    await RefreshTabsListOnlyAsync().ConfigureAwait(false);
                    NotifyPageVisitedIfNeeded();
                });
            }
            else if (method == "Page.frameNavigated" && hasParams && prm.TryGetProperty("frame", out JsonElement fr))
            {
                if (!fr.TryGetProperty("parentId", out _))
                {
                    if (fr.TryGetProperty("url", out JsonElement uE))
                    {
                        String? u = uE.GetString();
                        if (!String.IsNullOrEmpty(u)) CurrentUrl = u;
                    }

                    if (IsLoading) LoadProgressPct = Math.Max(LoadProgressPct, 42);
                    EditableFocused = false;
                    FindMatchCount = 0;
                    FindActiveIndex = 0;
                    Volatile.Write(ref _activeSelection, null);
                    Dirty = true;
                    _ = Task.Run(RefreshNavigationHistoryAsync);
                }
            }
            else if (method == "Page.navigatedWithinDocument" && hasParams)
            {
                if (prm.TryGetProperty("url", out JsonElement uE))
                {
                    String? u = uE.GetString();
                    if (!String.IsNullOrEmpty(u)) CurrentUrl = u;
                }

                Dirty = true;
                _ = Task.Run(async () =>
                {
                    await RefreshNavigationHistoryAsync().ConfigureAwait(false);
                    NotifyPageVisitedIfNeeded();
                });
            }
            else if (method == "Page.javascriptDialogOpening" && hasParams)
            {
                String dType = prm.TryGetProperty("type", out JsonElement te) ? (te.GetString() ?? "alert") : "alert";
                String dMsg = prm.TryGetProperty("message", out JsonElement me) ? (me.GetString() ?? String.Empty) : String.Empty;
                String dDef = prm.TryGetProperty("defaultPrompt", out JsonElement pe) ? (pe.GetString() ?? String.Empty) : String.Empty;
                Volatile.Write(ref _pendingDialog, new BrowserJsDialog(dType, dMsg, dDef));
                Dirty = true;
            }
            else if (method == "Page.javascriptDialogClosed")
            {
                Volatile.Write(ref _pendingDialog, null);
                Dirty = true;
            }
            else if (method == "Target.targetCreated" && hasParams && prm.TryGetProperty("targetInfo", out JsonElement ti))
            {
                String tType = ti.TryGetProperty("type", out JsonElement tt) ? (tt.GetString() ?? String.Empty) : String.Empty;
                String tid = ti.TryGetProperty("targetId", out JsonElement idEl) ? (idEl.GetString() ?? String.Empty) : String.Empty;
                String opener = ti.TryGetProperty("openerId", out JsonElement opEl) ? (opEl.GetString() ?? String.Empty) : String.Empty;
                if (tType.Equals("page", StringComparison.OrdinalIgnoreCase) && !String.IsNullOrEmpty(tid) && tid != ActiveTargetId)
                {
                    Boolean fromActive = String.Equals(opener, ActiveTargetId, StringComparison.Ordinal);
                    if (fromActive)
                    {
                        // target="_blank" or window.open() from current page -> auto-switch to the new tab!
                        SwitchTab(tid);
                    }
                    else
                    {
                        _ = Task.Run(RefreshTabsListOnlyAsync);
                    }
                }
            }
            else if (method is "Target.targetDestroyed" or "Target.targetInfoChanged")
            {
                _ = Task.Run(RefreshTabsListOnlyAsync);
            }
            else if (method == "Browser.downloadProgress" && hasParams)
            {
                String st = prm.TryGetProperty("state", out JsonElement se) ? (se.GetString() ?? String.Empty) : String.Empty;
                if (st.Equals("completed", StringComparison.OrdinalIgnoreCase))
                {
                    OnDownloadCompleted?.Invoke("Saved to Downloads");
                }
            }
        }
        catch
        {
            // Ignore malformed telemetry packets.
        }
    }

    private void NotifyPageVisitedIfNeeded()
    {
        String url = CurrentUrl;
        if (String.IsNullOrWhiteSpace(url) ||
            url.Equals("about:blank", StringComparison.OrdinalIgnoreCase) ||
            url.Equals(_lastCommittedUrl, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            _lastCommittedUrl = url;
            OnPageVisited?.Invoke(String.IsNullOrWhiteSpace(CurrentTitle) ? url : CurrentTitle, url);
        }
    }

    private Byte[] BuildCdpPayload(Int32 id, String method, Action<Utf8JsonWriter>? writeParams)
    {
        using MemoryStream ms = new();
        using (Utf8JsonWriter w = new(ms))
        {
            w.WriteStartObject();
            w.WriteNumber("id", id);
            w.WriteString("method", method);
            if (writeParams is not null)
            {
                w.WritePropertyName("params");
                w.WriteStartObject();
                writeParams(w);
                w.WriteEndObject();
            }

            w.WriteEndObject();
        }

        return ms.ToArray();
    }

    private async Task SendCommandNoReplyAsync(String method, Action<Utf8JsonWriter>? writeParams)
    {
        ClientWebSocket? sock = _ws;
        if (sock is null || sock.State != WebSocketState.Open) return;

        Int32 id = Interlocked.Increment(ref _nextCmdId);
        Byte[] payload = BuildCdpPayload(id, method, writeParams);
        try
        {
            Task sendTask;
            lock (_sendLock)
            {
                sendTask = sock.SendAsync(new ArraySegment<Byte>(payload), WebSocketMessageType.Text, true, _cts.Token);
            }

            await sendTask.ConfigureAwait(false);
        }
        catch { }
    }

    private async Task<String?> SendCommandAsync(String method, Action<Utf8JsonWriter>? writeParams, Int32 timeoutMs = 4000)
    {
        ClientWebSocket? sock = _ws;
        if (sock is null || sock.State != WebSocketState.Open) return null;

        Int32 id = Interlocked.Increment(ref _nextCmdId);
        TaskCompletionSource<String?> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_pending)
        {
            _pending[id] = tcs;
        }

        Byte[] payload = BuildCdpPayload(id, method, writeParams);
        try
        {
            Task sendTask;
            lock (_sendLock)
            {
                sendTask = sock.SendAsync(new ArraySegment<Byte>(payload), WebSocketMessageType.Text, true, _cts.Token);
            }

            await sendTask.ConfigureAwait(false);
        }
        catch
        {
            lock (_pending) { _pending.Remove(id); }
            return null;
        }

        using CancellationTokenSource waitCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        waitCts.CancelAfter(timeoutMs);
        try
        {
            return await tcs.Task.WaitAsync(waitCts.Token).ConfigureAwait(false);
        }
        catch
        {
            lock (_pending) { _pending.Remove(id); }
            return null;
        }
    }

    // =========================================================================
    // PUBLIC BROWSER ACTIONS (Navigation, Viewport, Touch/Scroll, Keyboard, Tabs)
    // =========================================================================

    public void Navigate(String url)
    {
        CurrentUrl = url;
        IsLoading = true;
        LoadProgressPct = 14;
        EditableFocused = false;
        FindMatchCount = 0;
        FindActiveIndex = 0;
        Volatile.Write(ref _activeSelection, null);
        Volatile.Write(ref _pendingDialog, null);
        Dirty = true;
        _ = Task.Run(async () =>
        {
            await SendCommandAsync("Page.navigate", w => w.WriteString("url", url)).ConfigureAwait(false);
        });
    }

    public void Reload()
    {
        IsLoading = true;
        LoadProgressPct = 15;
        Volatile.Write(ref _activeSelection, null);
        Dirty = true;
        _ = SendCommandNoReplyAsync("Page.reload", null);
    }

    public void StopLoading()
    {
        IsLoading = false;
        LoadProgressPct = 100;
        Dirty = true;
        _ = SendCommandNoReplyAsync("Page.stopLoading", null);
    }

    public void GoBack() => _ = NavigateHistoryDeltaAsync(-1);

    public void GoForward() => _ = NavigateHistoryDeltaAsync(+1);

    private async Task NavigateHistoryDeltaAsync(Int32 delta)
    {
        String? json = await SendCommandAsync("Page.getNavigationHistory", null).ConfigureAwait(false);
        if (String.IsNullOrEmpty(json)) return;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            Int32 idx = doc.RootElement.GetProperty("currentIndex").GetInt32();
            JsonElement entries = doc.RootElement.GetProperty("entries");
            Int32 targetIdx = idx + delta;
            if (targetIdx < 0 || targetIdx >= entries.GetArrayLength()) return;
            Int32 entryId = entries[targetIdx].GetProperty("id").GetInt32();
            IsLoading = true;
            LoadProgressPct = 20;
            Dirty = true;
            await SendCommandAsync("Page.navigateToHistoryEntry", w => w.WriteNumber("entryId", entryId)).ConfigureAwait(false);
            await RefreshNavigationHistoryAsync().ConfigureAwait(false);
        }
        catch { }
    }

    private async Task RefreshNavigationHistoryAsync()
    {
        String? json = await SendCommandAsync("Page.getNavigationHistory", null).ConfigureAwait(false);
        if (String.IsNullOrEmpty(json)) return;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            Int32 idx = doc.RootElement.GetProperty("currentIndex").GetInt32();
            JsonElement entries = doc.RootElement.GetProperty("entries");
            Int32 count = entries.GetArrayLength();
            CanGoBack = idx > 0;
            CanGoForward = idx + 1 < count;
            if (idx >= 0 && idx < count)
            {
                JsonElement cur = entries[idx];
                if (cur.TryGetProperty("url", out JsonElement uE) && !String.IsNullOrEmpty(uE.GetString()))
                {
                    CurrentUrl = uE.GetString()!;
                }

                if (cur.TryGetProperty("title", out JsonElement tE) && !String.IsNullOrEmpty(tE.GetString()))
                {
                    CurrentTitle = tE.GetString()!;
                }
            }

            Dirty = true;
        }
        catch { }
    }

    private async Task RefreshTabsListOnlyAsync()
    {
        List<ChromiumTabInfo> found = await FetchTabsAsync(_cts.Token).ConfigureAwait(false);
        if (found.Count == 0) return;
        lock (Tabs)
        {
            Tabs.Clear();
            Tabs.AddRange(found);
        }

        for (Int32 i = 0; i < found.Count; i++)
        {
            if (found[i].Id == ActiveTargetId)
            {
                if (!String.IsNullOrEmpty(found[i].Title)) CurrentTitle = found[i].Title;
                if (!String.IsNullOrEmpty(found[i].Url)) CurrentUrl = found[i].Url;
                break;
            }
        }

        Dirty = true;
    }

    public void ResizeViewport(Int32 physW, Int32 physH, Single dpr)
    {
        Int32 cw = Math.Clamp(physW, 240, 1920);
        Int32 ch = Math.Clamp(physH, 160, 1920);
        Single cd = Math.Clamp(dpr, 1.0f, 4.5f);
        if (cw == _vpW && ch == _vpH && MathF.Abs(cd - _dpr) < 0.02f) return;
        _vpW = cw;
        _vpH = ch;
        _dpr = cd;
        if (IsReady)
        {
            _ = Task.Run(ApplyViewportMetricsAsync);
        }
    }

    public void SetDesktopMode(Boolean desktop)
    {
        if (_desktopMode == desktop) return;
        _desktopMode = desktop;
        Dirty = true;
        _ = Task.Run(async () =>
        {
            String ua = desktop
                ? "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36"
                : "Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Mobile Safari/537.36";
            await SendCommandAsync("Emulation.setUserAgentOverride", w => w.WriteString("userAgent", ua)).ConfigureAwait(false);
            await ApplyViewportMetricsAsync().ConfigureAwait(false);
            await SendCommandAsync("Page.reload", null).ConfigureAwait(false);
        });
    }

    public void SetDarkWebMode(Boolean enabled)
    {
        if (_darkWebMode == enabled) return;
        _darkWebMode = enabled;
        Dirty = true;
        _ = SendCommandNoReplyAsync("Emulation.setAutoDarkModeOverride", w => w.WriteBoolean("enabled", enabled));
    }

    public void ResolveJsDialog(Boolean accept, String? promptText = null)
    {
        BrowserJsDialog? dlg = Interlocked.Exchange(ref _pendingDialog, null);
        Dirty = true;
        if (dlg is null) return;
        _ = SendCommandNoReplyAsync("Page.handleJavaScriptDialog", w =>
        {
            w.WriteBoolean("accept", accept);
            if (promptText is not null && dlg.Type.Equals("prompt", StringComparison.OrdinalIgnoreCase))
            {
                w.WriteString("promptText", promptText);
            }
        });
    }

    public void ClearBrowsingData()
    {
        _ = Task.Run(async () =>
        {
            await SendCommandAsync("Network.enable", null).ConfigureAwait(false);
            await SendCommandAsync("Network.clearBrowserCookies", null).ConfigureAwait(false);
            await SendCommandAsync("Network.clearBrowserCache", null).ConfigureAwait(false);
        });
    }

    public void FindInPage(String query)
    {
        if (!IsReady) return;
        String clean = query.Trim();
        if (String.IsNullOrEmpty(clean))
        {
            ClearFindInPage();
            return;
        }

        String escaped = EscapeJsString(clean);
        String js = $$"""
            (function(){
              try {
                document.querySelectorAll('mark[data-lumos-find]').forEach(function(m){
                  var p = m.parentNode;
                  if (p) { p.replaceChild(document.createTextNode(m.textContent || ''), m); p.normalize(); }
                });
                var q = ({{escaped}}).toLowerCase();
                if (!q) return 0;
                var marks = [];
                var walker = document.createTreeWalker(document.body || document.documentElement, NodeFilter.SHOW_TEXT, null);
                var nodes = [];
                var n;
                while ((n = walker.nextNode())) {
                  var pt = n.parentElement ? n.parentElement.tagName : '';
                  if (/^(SCRIPT|STYLE|NOSCRIPT|TEXTAREA|INPUT|SELECT)$/i.test(pt)) continue;
                  if (n.nodeValue && n.nodeValue.toLowerCase().indexOf(q) >= 0) nodes.push(n);
                }
                for (var i = 0; i < nodes.length && marks.length < 200; i++) {
                  var tn = nodes[i];
                  var txt = tn.nodeValue;
                  var low = txt.toLowerCase();
                  var idx = 0, pos;
                  var frag = document.createDocumentFragment();
                  while ((pos = low.indexOf(q, idx)) >= 0 && marks.length < 200) {
                    if (pos > idx) frag.appendChild(document.createTextNode(txt.slice(idx, pos)));
                    var mk = document.createElement('mark');
                    mk.setAttribute('data-lumos-find', '1');
                    mk.style.background = '#FFE082';
                    mk.style.color = '#14171F';
                    mk.style.padding = '0 1px';
                    mk.textContent = txt.slice(pos, pos + q.length);
                    frag.appendChild(mk);
                    marks.push(mk);
                    idx = pos + q.length;
                  }
                  if (idx < txt.length) frag.appendChild(document.createTextNode(txt.slice(idx)));
                  if (tn.parentNode) tn.parentNode.replaceChild(frag, tn);
                }
                window.__lumosFindMarks = marks;
                window.__lumosFindIdx = 0;
                if (marks.length > 0) {
                  marks[0].style.background = '#9B1650';
                  marks[0].style.color = '#FFFFFF';
                  marks[0].scrollIntoView({block:'center', behavior:'instant'});
                }
                return marks.length;
              } catch (_) { return 0; }
            })()
            """;

        _ = Task.Run(async () =>
        {
            String? json = await SendCommandAsync("Runtime.evaluate", w =>
            {
                w.WriteString("expression", js);
                w.WriteBoolean("returnByValue", true);
            }).ConfigureAwait(false);
            Int32 cnt = 0;
            if (!String.IsNullOrEmpty(json))
            {
                try
                {
                    using JsonDocument doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("result", out JsonElement rE) &&
                        rE.TryGetProperty("value", out JsonElement vE) &&
                        vE.TryGetInt32(out Int32 parsed))
                    {
                        cnt = parsed;
                    }
                }
                catch { }
            }

            FindMatchCount = cnt;
            FindActiveIndex = cnt > 0 ? 1 : 0;
            Dirty = true;
        });
    }

    public void FindStep(Int32 delta)
    {
        if (!IsReady || FindMatchCount <= 0) return;
        Int32 step = delta >= 0 ? 1 : -1;
        String js = $$"""
            (function(){
              var m = window.__lumosFindMarks || [];
              if (!m.length) return 0;
              var prev = window.__lumosFindIdx || 0;
              if (m[prev]) { m[prev].style.background = '#FFE082'; m[prev].style.color = '#14171F'; }
              var next = (prev + ({{step}}) + m.length) % m.length;
              window.__lumosFindIdx = next;
              if (m[next]) {
                m[next].style.background = '#9B1650';
                m[next].style.color = '#FFFFFF';
                m[next].scrollIntoView({block:'center', behavior:'instant'});
              }
              return next + 1;
            })()
            """;

        _ = Task.Run(async () =>
        {
            String? json = await SendCommandAsync("Runtime.evaluate", w =>
            {
                w.WriteString("expression", js);
                w.WriteBoolean("returnByValue", true);
            }).ConfigureAwait(false);
            if (!String.IsNullOrEmpty(json))
            {
                try
                {
                    using JsonDocument doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("result", out JsonElement rE) &&
                        rE.TryGetProperty("value", out JsonElement vE) &&
                        vE.TryGetInt32(out Int32 idx1))
                    {
                        FindActiveIndex = idx1;
                        Dirty = true;
                    }
                }
                catch { }
            }
        });
    }

    public void ClearFindInPage()
    {
        FindMatchCount = 0;
        FindActiveIndex = 0;
        Volatile.Write(ref _activeSelection, null);
        Dirty = true;
        if (!IsReady) return;
        const String js = """
            (function(){
              try {
                document.querySelectorAll('mark[data-lumos-find]').forEach(function(m){
                  var p = m.parentNode;
                  if (p) { p.replaceChild(document.createTextNode(m.textContent || ''), m); p.normalize(); }
                });
                window.__lumosFindMarks = [];
                window.__lumosFindIdx = 0;
              } catch (_) {}
            })()
            """;
        _ = SendCommandNoReplyAsync("Runtime.evaluate", w => w.WriteString("expression", js));
    }

    private Single EffectiveDpr() => _desktopMode ? MathF.Max(1.0f, _vpW / 980.0f) : _dpr;

    private async Task ApplyViewportMetricsAsync()
    {
        Single effDpr = EffectiveDpr();
        Single rScale = ComputeRenderScale(_vpW);
        Int32 cssW = Math.Max(240, (Int32)MathF.Round(_vpW / effDpr));
        Int32 cssH = Math.Max(160, (Int32)MathF.Round(_vpH / effDpr));
        Single renderDpr = effDpr * rScale;
        Double viewScale = Math.Clamp(renderDpr / (Double)MathF.Max(0.8f, _startupWindowDpr), 0.25, 3.0);

        await SendCommandAsync("Emulation.setDeviceMetricsOverride", w =>
        {
            w.WriteNumber("width", cssW);
            w.WriteNumber("height", cssH);
            w.WriteNumber("deviceScaleFactor", renderDpr);
            w.WriteBoolean("mobile", !_desktopMode);
            w.WriteNumber("scale", viewScale);
            w.WriteNumber("screenWidth", cssW);
            w.WriteNumber("screenHeight", cssH);
            w.WriteNumber("positionX", 0);
            w.WriteNumber("positionY", 0);
        }).ConfigureAwait(false);
    }

    public void TriggerLongPressSelection(Int32 physX, Int32 physY)
    {
        if (!IsReady) return;
        Volatile.Write(ref _lastInteractionMs, Environment.TickCount64);
        Single effDpr = EffectiveDpr();
        Double cx = Math.Clamp(physX / effDpr, 0.0, _vpW / effDpr);
        Double cy = Math.Clamp(physY / effDpr, 0.0, _vpH / effDpr);

        String js = $$"""
            (function(){
              try {
                var x = {{cx.ToString("0.##", CultureInfo.InvariantCulture)}};
                var y = {{cy.ToString("0.##", CultureInfo.InvariantCulture)}};
                var el = document.elementFromPoint(x, y);
                var linkEl = el && el.closest ? el.closest('a[href]') : null;
                var linkUrl = linkEl ? (linkEl.href || '') : '';
                var linkText = linkEl ? (linkEl.innerText || linkEl.textContent || '').trim().slice(0, 140) : '';
                var editable = false;
                if (el) {
                  var tag = (el.tagName || '').toUpperCase();
                  editable = !!el.isContentEditable || tag === 'TEXTAREA' || (tag === 'INPUT' && !/^(button|submit|reset|checkbox|radio|hidden|file|image|range|color)$/i.test(el.type || 'text'));
                }
                var selText = '';
                var rTop = y - 16, rBot = y + 16;
                var range = document.caretRangeFromPoint ? document.caretRangeFromPoint(x, y) : null;
                if (!range && document.caretPositionFromPoint) {
                  var pos = document.caretPositionFromPoint(x, y);
                  if (pos && pos.offsetNode) {
                    range = document.createRange();
                    range.setStart(pos.offsetNode, pos.offset);
                    range.setEnd(pos.offsetNode, pos.offset);
                  }
                }
                if (range && range.startContainer && range.startContainer.nodeType === 3) {
                  var txt = range.startContainer.nodeValue || '';
                  var idx = Math.max(0, Math.min(range.startOffset, txt.length));
                  var s = idx, e = idx;
                  var isWord = function(ch) { return /[\p{L}\p{N}_\-']/u.test(ch); };
                  while (s > 0 && isWord(txt[s - 1])) s--;
                  while (e < txt.length && isWord(txt[e])) e++;
                  if (e === s && txt.trim().length > 0) {
                    while (s > 0 && !/\s/.test(txt[s - 1])) s--;
                    while (e < txt.length && !/\s/.test(txt[e])) e++;
                  }
                  if (e > s) {
                    range.setStart(range.startContainer, s);
                    range.setEnd(range.startContainer, e);
                    var sel = window.getSelection();
                    if (sel) { sel.removeAllRanges(); sel.addRange(range); }
                    selText = range.toString().trim();
                    var rect = range.getBoundingClientRect();
                    if (rect && rect.height > 0) { rTop = rect.top; rBot = rect.bottom; }
                  }
                }
                if (!selText && el && !editable) {
                  var fallback = (el.innerText || el.textContent || '').trim();
                  if (fallback.length > 0 && fallback.length <= 240) {
                    selText = fallback;
                    var r2 = el.getBoundingClientRect();
                    if (r2 && r2.height > 0) { rTop = r2.top; rBot = r2.bottom; }
                  }
                }
                return JSON.stringify({ text: selText, linkUrl: linkUrl, linkText: linkText, editable: editable, top: rTop, bottom: rBot });
              } catch (_) { return ''; }
            })()
            """;

        _ = Task.Run(async () =>
        {
            String? json = await SendCommandAsync("Runtime.evaluate", w =>
            {
                w.WriteString("expression", js);
                w.WriteBoolean("returnByValue", true);
            }).ConfigureAwait(false);
            ParseAndPublishSelection(json, physX, physY, effDpr);
        });
    }

    public void ExpandSelection()
    {
        if (!IsReady) return;
        Volatile.Write(ref _lastInteractionMs, Environment.TickCount64);
        Single effDpr = EffectiveDpr();
        BrowserSelectionInfo? cur = ActiveSelection;
        Int32 anchorX = cur?.AnchorPhysX ?? (_vpW / 2);
        Int32 anchorY = cur?.RectTopPhys ?? (_vpH / 2);

        const String js = """
            (function(){
              try {
                var sel = window.getSelection();
                if (!sel || sel.rangeCount === 0) return '';
                var r = sel.getRangeAt(0);
                var el = r.commonAncestorContainer;
                if (el && el.nodeType === 3) el = el.parentElement;
                if (!el) return '';
                var block = el.closest ? (el.closest('p,li,h1,h2,h3,h4,blockquote,td,th,div,article,section') || el) : el;
                var nr = document.createRange();
                nr.selectNodeContents(block);
                sel.removeAllRanges();
                sel.addRange(nr);
                var txt = sel.toString().trim();
                var rect = nr.getBoundingClientRect();
                return JSON.stringify({ text: txt.slice(0, 4000), linkUrl: '', linkText: '', editable: false, top: rect.top, bottom: rect.bottom });
              } catch (_) { return ''; }
            })()
            """;

        _ = Task.Run(async () =>
        {
            String? json = await SendCommandAsync("Runtime.evaluate", w =>
            {
                w.WriteString("expression", js);
                w.WriteBoolean("returnByValue", true);
            }).ConfigureAwait(false);
            ParseAndPublishSelection(json, anchorX, anchorY, effDpr);
        });
    }

    public void SelectAllText()
    {
        if (!IsReady) return;
        Volatile.Write(ref _lastInteractionMs, Environment.TickCount64);
        Single effDpr = EffectiveDpr();
        BrowserSelectionInfo? cur = ActiveSelection;
        Int32 anchorX = cur?.AnchorPhysX ?? (_vpW / 2);

        const String js = """
            (function(){
              try {
                document.execCommand('selectAll');
                var sel = window.getSelection();
                var txt = sel ? sel.toString().trim() : '';
                return JSON.stringify({ text: txt.slice(0, 8000), linkUrl: '', linkText: '', editable: false, top: 80, bottom: 140 });
              } catch (_) { return ''; }
            })()
            """;

        _ = Task.Run(async () =>
        {
            String? json = await SendCommandAsync("Runtime.evaluate", w =>
            {
                w.WriteString("expression", js);
                w.WriteBoolean("returnByValue", true);
            }).ConfigureAwait(false);
            ParseAndPublishSelection(json, anchorX, 120, effDpr);
        });
    }

    public void ClearSelection()
    {
        Volatile.Write(ref _activeSelection, null);
        Dirty = true;
        if (!IsReady) return;
        _ = SendCommandNoReplyAsync("Runtime.evaluate", w =>
            w.WriteString("expression", "try{var s=window.getSelection();if(s)s.removeAllRanges();}catch(_){}"));
    }

    private void ParseAndPublishSelection(String? cdpJson, Int32 physX, Int32 physY, Single effDpr)
    {
        if (String.IsNullOrEmpty(cdpJson)) return;
        try
        {
            using JsonDocument outer = JsonDocument.Parse(cdpJson);
            if (!outer.RootElement.TryGetProperty("result", out JsonElement rE) ||
                !rE.TryGetProperty("value", out JsonElement vE) ||
                vE.ValueKind != JsonValueKind.String)
            {
                return;
            }

            String innerJson = vE.GetString() ?? String.Empty;
            if (String.IsNullOrEmpty(innerJson)) return;

            using JsonDocument inner = JsonDocument.Parse(innerJson);
            JsonElement root = inner.RootElement;
            String text = root.TryGetProperty("text", out JsonElement tE) ? (tE.GetString() ?? String.Empty).Trim() : String.Empty;
            String linkUrl = root.TryGetProperty("linkUrl", out JsonElement luE) ? (luE.GetString() ?? String.Empty).Trim() : String.Empty;
            String linkText = root.TryGetProperty("linkText", out JsonElement ltE) ? (ltE.GetString() ?? String.Empty).Trim() : String.Empty;
            Boolean editable = root.TryGetProperty("editable", out JsonElement edE) && edE.ValueKind == JsonValueKind.True;
            Double topCss = root.TryGetProperty("top", out JsonElement topE) && topE.TryGetDouble(out Double td) ? td : (physY / effDpr);
            Double botCss = root.TryGetProperty("bottom", out JsonElement botE) && botE.TryGetDouble(out Double bd) ? bd : (physY / effDpr) + 20.0;

            if (String.IsNullOrEmpty(text) && String.IsNullOrEmpty(linkUrl) && !editable)
            {
                return;
            }

            Int32 topPhys = Math.Clamp((Int32)Math.Round(topCss * effDpr), 0, _vpH);
            Int32 botPhys = Math.Clamp((Int32)Math.Round(botCss * effDpr), topPhys, _vpH);
            Volatile.Write(ref _activeSelection, new BrowserSelectionInfo(text, linkUrl, linkText, editable, physX, topPhys, botPhys));
            Dirty = true;
        }
        catch { }
    }

    public void SendTap(Int32 physX, Int32 physY)
    {
        if (!IsReady) return;
        Volatile.Write(ref _lastInteractionMs, Environment.TickCount64);
        Volatile.Write(ref _activeSelection, null);
        Single effDpr = EffectiveDpr();
        Double cx = Math.Clamp(physX / effDpr, 0.0, _vpW / effDpr);
        Double cy = Math.Clamp(physY / effDpr, 0.0, _vpH / effDpr);

        _ = Task.Run(async () =>
        {
            await SendCommandAsync("Input.dispatchMouseEvent", w =>
            {
                w.WriteString("type", "mouseMoved");
                w.WriteNumber("x", cx);
                w.WriteNumber("y", cy);
            }).ConfigureAwait(false);

            await SendCommandAsync("Input.dispatchMouseEvent", w =>
            {
                w.WriteString("type", "mousePressed");
                w.WriteNumber("x", cx);
                w.WriteNumber("y", cy);
                w.WriteString("button", "left");
                w.WriteNumber("clickCount", 1);
            }).ConfigureAwait(false);

            await SendCommandAsync("Input.dispatchMouseEvent", w =>
            {
                w.WriteString("type", "mouseReleased");
                w.WriteNumber("x", cx);
                w.WriteNumber("y", cy);
                w.WriteString("button", "left");
                w.WriteNumber("clickCount", 1);
            }).ConfigureAwait(false);

            // Move virtual pointer off-screen so Chromium clears desktop link-hover status bubbles
            await SendCommandNoReplyAsync("Input.dispatchMouseEvent", w =>
            {
                w.WriteString("type", "mouseMoved");
                w.WriteNumber("x", -10);
                w.WriteNumber("y", -10);
            }).ConfigureAwait(false);

            await Task.Delay(95).ConfigureAwait(false);
            Boolean focused = await CheckEditableFocusAsync().ConfigureAwait(false);
            if (!focused)
            {
                // Second check for async JS frameworks (Google Search, SPA modals, etc.)
                await Task.Delay(180).ConfigureAwait(false);
                _ = await CheckEditableFocusAsync().ConfigureAwait(false);
            }
        });
    }

    public void SendScroll(Int32 physX, Int32 physY, Int32 wheelDeltaX, Int32 wheelDeltaY)
    {
        if (!IsReady || (wheelDeltaX == 0 && wheelDeltaY == 0)) return;
        Volatile.Write(ref _lastInteractionMs, Environment.TickCount64);
        Boolean startPump = false;
        lock (_scrollLock)
        {
            _scrollPhysX = Math.Clamp(physX, 10, Math.Max(10, _vpW - 10));
            _scrollPhysY = Math.Clamp(physY, 10, Math.Max(10, _vpH - 10));
            _scrollAccDx += wheelDeltaX;
            _scrollAccDy += wheelDeltaY;
            if (!_scrollPumpActive)
            {
                _scrollPumpActive = true;
                startPump = true;
            }
        }

        if (startPump)
        {
            _ = Task.Run(FlushScrollLoopAsync);
        }
    }

    private async Task FlushScrollLoopAsync()
    {
        try
        {
            while (!_cts.Token.IsCancellationRequested)
            {
                Double rawDx, rawDy;
                Int32 px, py;
                lock (_scrollLock)
                {
                    if (Math.Abs(_scrollAccDx) < 0.5 && Math.Abs(_scrollAccDy) < 0.5)
                    {
                        _scrollAccDx = 0;
                        _scrollAccDy = 0;
                        _scrollPumpActive = false;
                        return;
                    }

                    rawDx = _scrollAccDx;
                    rawDy = _scrollAccDy;
                    px = _scrollPhysX;
                    py = _scrollPhysY;
                    _scrollAccDx = 0;
                    _scrollAccDy = 0;
                }

                Single effDpr = EffectiveDpr();
                Double cx = Math.Clamp(px / effDpr, 8.0, Math.Max(8.0, (_vpW / effDpr) - 8.0));
                Double cy = Math.Clamp(py / effDpr, 8.0, Math.Max(8.0, (_vpH / effDpr) - 8.0));
                Double dx = rawDx / effDpr;
                Double dy = rawDy / effDpr;

                await SendCommandNoReplyAsync("Input.dispatchMouseEvent", w =>
                {
                    w.WriteString("type", "mouseWheel");
                    w.WriteNumber("x", cx);
                    w.WriteNumber("y", cy);
                    w.WriteNumber("deltaX", dx);
                    w.WriteNumber("deltaY", dy);
                }).ConfigureAwait(false);

                await Task.Delay(6, _cts.Token).ConfigureAwait(false);
            }
        }
        catch
        {
            lock (_scrollLock)
            {
                _scrollPumpActive = false;
            }
        }
    }

    public void SendInsertText(String text)
    {
        if (!IsReady || String.IsNullOrEmpty(text)) return;
        _ = SendCommandNoReplyAsync("Input.insertText", w => w.WriteString("text", text));
    }

    public void SendSpecialKey(String key, String code, Int32 vk, String? commitText = null)
    {
        if (!IsReady) return;
        _ = Task.Run(async () =>
        {
            await SendCommandAsync("Input.dispatchKeyEvent", w =>
            {
                w.WriteString("type", "rawKeyDown");
                w.WriteString("key", key);
                w.WriteString("code", code);
                w.WriteNumber("windowsVirtualKeyCode", vk);
                w.WriteNumber("nativeVirtualKeyCode", vk);
                if (!String.IsNullOrEmpty(commitText)) w.WriteString("text", commitText);
            }).ConfigureAwait(false);

            if (!String.IsNullOrEmpty(commitText))
            {
                await SendCommandAsync("Input.dispatchKeyEvent", w =>
                {
                    w.WriteString("type", "char");
                    w.WriteString("text", commitText);
                }).ConfigureAwait(false);
            }

            await SendCommandAsync("Input.dispatchKeyEvent", w =>
            {
                w.WriteString("type", "keyUp");
                w.WriteString("key", key);
                w.WriteString("code", code);
                w.WriteNumber("windowsVirtualKeyCode", vk);
                w.WriteNumber("nativeVirtualKeyCode", vk);
            }).ConfigureAwait(false);

            if (key == "Enter")
            {
                EditableFocused = false;
                Dirty = true;
            }
        });
    }

    public void BlurActiveElement()
    {
        EditableFocused = false;
        Dirty = true;
        _ = SendCommandNoReplyAsync("Runtime.evaluate", w =>
            w.WriteString("expression", "if(document.activeElement&&document.activeElement.blur)document.activeElement.blur();"));
    }

    private async Task<Boolean> CheckEditableFocusAsync()
    {
        const String js = """
            (function(){
              let e = document.activeElement;
              while (e && e.shadowRoot && e.shadowRoot.activeElement) e = e.shadowRoot.activeElement;
              if (!e) return false;
              let t = (e.tagName || '').toUpperCase();
              let ed = e.isContentEditable || t === 'TEXTAREA' || (t === 'INPUT' && !/^(button|submit|reset|checkbox|radio|hidden|file|image|range|color)$/i.test(e.type || 'text'));
              if (ed && e.scrollIntoView) { try { e.scrollIntoView({block:'center', behavior:'instant'}); } catch(_) {} }
              return !!ed;
            })()
            """;
        String? json = await SendCommandAsync("Runtime.evaluate", w =>
        {
            w.WriteString("expression", js);
            w.WriteBoolean("returnByValue", true);
        }).ConfigureAwait(false);
        if (String.IsNullOrEmpty(json)) return EditableFocused;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("result", out JsonElement rE) &&
                rE.TryGetProperty("value", out JsonElement vE) &&
                vE.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                Boolean focused = vE.GetBoolean();
                if (focused != EditableFocused)
                {
                    EditableFocused = focused;
                    Dirty = true;
                }

                return focused;
            }
        }
        catch { }

        return EditableFocused;
    }

    public void CreateNewTab(String url)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                using HttpRequestMessage req = new(HttpMethod.Put, $"http://127.0.0.1:{_port}/json/new?{Uri.EscapeDataString(url)}");
                using HttpResponseMessage resp = await LocalHttp.SendAsync(req, _cts.Token).ConfigureAwait(false);
                if (resp.IsSuccessStatusCode)
                {
                    String body = await resp.Content.ReadAsStringAsync(_cts.Token).ConfigureAwait(false);
                    using JsonDocument doc = JsonDocument.Parse(body);
                    String? newId = doc.RootElement.TryGetProperty("id", out JsonElement idE) ? idE.GetString() : null;
                    if (!String.IsNullOrEmpty(newId))
                    {
                        _ = await LocalHttp.GetAsync($"http://127.0.0.1:{_port}/json/activate/{newId}", _cts.Token).ConfigureAwait(false);
                        await RefreshTabsAndConnectAsync(newId, _cts.Token).ConfigureAwait(false);
                        await ApplyViewportMetricsAsync().ConfigureAwait(false);
                        await RefreshNavigationHistoryAsync().ConfigureAwait(false);
                        Dirty = true;
                    }
                }
            }
            catch { }
        });
    }

    public void SwitchTab(String targetId)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                _ = await LocalHttp.GetAsync($"http://127.0.0.1:{_port}/json/activate/{targetId}", _cts.Token).ConfigureAwait(false);
                await RefreshTabsAndConnectAsync(targetId, _cts.Token).ConfigureAwait(false);
                await ApplyViewportMetricsAsync().ConfigureAwait(false);
                await RefreshNavigationHistoryAsync().ConfigureAwait(false);
                Dirty = true;
            }
            catch { }
        });
    }

    public void CloseTab(String targetId)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                _ = await LocalHttp.GetAsync($"http://127.0.0.1:{_port}/json/close/{targetId}", _cts.Token).ConfigureAwait(false);
                await Task.Delay(120, _cts.Token).ConfigureAwait(false);
                await RefreshTabsAndConnectAsync(preferTargetId: null, _cts.Token).ConfigureAwait(false);
                await ApplyViewportMetricsAsync().ConfigureAwait(false);
                await RefreshNavigationHistoryAsync().ConfigureAwait(false);
                Dirty = true;
            }
            catch { }
        });
    }

    public void CloseAllTabsExceptNew(String homeUrl)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                List<ChromiumTabInfo> existing = await FetchTabsAsync(_cts.Token).ConfigureAwait(false);
                using HttpRequestMessage req = new(HttpMethod.Put, $"http://127.0.0.1:{_port}/json/new?{Uri.EscapeDataString(homeUrl)}");
                using HttpResponseMessage resp = await LocalHttp.SendAsync(req, _cts.Token).ConfigureAwait(false);
                String? newId = null;
                if (resp.IsSuccessStatusCode)
                {
                    String body = await resp.Content.ReadAsStringAsync(_cts.Token).ConfigureAwait(false);
                    using JsonDocument doc = JsonDocument.Parse(body);
                    newId = doc.RootElement.TryGetProperty("id", out JsonElement idE) ? idE.GetString() : null;
                }

                for (Int32 i = 0; i < existing.Count; i++)
                {
                    if (existing[i].Id != newId)
                    {
                        try { _ = await LocalHttp.GetAsync($"http://127.0.0.1:{_port}/json/close/{existing[i].Id}", _cts.Token).ConfigureAwait(false); } catch { }
                    }
                }

                if (!String.IsNullOrEmpty(newId))
                {
                    _ = await LocalHttp.GetAsync($"http://127.0.0.1:{_port}/json/activate/{newId}", _cts.Token).ConfigureAwait(false);
                }

                await Task.Delay(120, _cts.Token).ConfigureAwait(false);
                await RefreshTabsAndConnectAsync(newId, _cts.Token).ConfigureAwait(false);
                await ApplyViewportMetricsAsync().ConfigureAwait(false);
                await RefreshNavigationHistoryAsync().ConfigureAwait(false);
                Dirty = true;
            }
            catch { }
        });
    }

    public async Task<String> DumpDiagnosticsAsync()
    {
        StringBuilder sb = new();
        sb.AppendLine($"CHROMIUM_READY: {IsReady}  LOADING: {IsLoading} ({LoadProgressPct}%)  ERROR: '{ErrorMessage}'");
        sb.AppendLine($"URL: {CurrentUrl}");
        sb.AppendLine($"TITLE: {CurrentTitle}");
        sb.AppendLine($"VIEWPORT: {_vpW}x{_vpH} (dpr={EffectiveDpr():0.00} desktop={_desktopMode} darkWeb={_darkWebMode})  XVFB: {_xvfbWidth}x{_xvfbHeight} stride={_xvfbStride}");
        lock (Tabs)
        {
            sb.AppendLine($"TABS: {Tabs.Count} (active={ActiveTargetId})");
        }

        lock (_frameLock)
        {
            sb.AppendLine($"FRAME: {(_latestFrame is not null ? $"{_latestFrame.Width}x{_latestFrame.Height}" : "null")}  HASH: 0x{_lastFrameHash:X16}");
        }

        if (IsReady)
        {
            String? textRes = await SendCommandAsync("Runtime.evaluate", w =>
            {
                w.WriteString("expression", "(document.body && document.body.innerText ? document.body.innerText.slice(0, 600) : '')");
                w.WriteBoolean("returnByValue", true);
            }).ConfigureAwait(false);
            if (!String.IsNullOrEmpty(textRes))
            {
                sb.AppendLine($"INNER_TEXT: {textRes}");
            }
        }

        return sb.ToString();
    }

    // =========================================================================
    // ZERO-COPY MMAP + SIMD TRIPLE-BUFFERED XVFB XWD FRAMEBUFFER READER
    // =========================================================================

    private async Task FrameCaptureLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            Boolean changed = false;
            try
            {
                if (_xvfbMap == IntPtr.Zero)
                {
                    TryOpenXvfbFile();
                }

                if (_xvfbMap != IntPtr.Zero)
                {
                    if (ReadXvfbViewport())
                    {
                        Interlocked.Increment(ref _frameSeq);
                        Dirty = true;
                        changed = true;
                    }
                }
            }
            catch
            {
                CloseXvfbHandle();
            }

            Int64 sinceTouch = Environment.TickCount64 - Volatile.Read(ref _lastInteractionMs);
            Int32 delayMs = (changed || IsLoading || sinceTouch < 1800) ? 8 : 45;
            await Task.Delay(delayMs, token).ConfigureAwait(false);
        }
    }

    private unsafe void TryOpenXvfbFile()
    {
        if (!File.Exists(DefaultXvfbFile)) return;
        Int32 fd = NativeLinuxInterop.Open(DefaultXvfbFile, NativeLinuxInterop.O_RDONLY);
        if (fd < 0) return;

        Byte* hdr = stackalloc Byte[104];
        IntPtr read = NativeLinuxInterop.Pread(fd, hdr, (UIntPtr)104, IntPtr.Zero);
        if (read < 100)
        {
            NativeLinuxInterop.Close(fd);
            return;
        }

        ReadOnlySpan<Byte> hSpan = new(hdr, 104);
        UInt32 headerSize = BinaryPrimitives.ReadUInt32BigEndian(hSpan.Slice(0, 4));
        UInt32 fileVersion = BinaryPrimitives.ReadUInt32BigEndian(hSpan.Slice(4, 4));
        UInt32 pixW = BinaryPrimitives.ReadUInt32BigEndian(hSpan.Slice(16, 4));
        UInt32 pixH = BinaryPrimitives.ReadUInt32BigEndian(hSpan.Slice(20, 4));
        UInt32 bpp = BinaryPrimitives.ReadUInt32BigEndian(hSpan.Slice(44, 4));
        UInt32 bytesPerLine = BinaryPrimitives.ReadUInt32BigEndian(hSpan.Slice(48, 4));
        UInt32 redMask = BinaryPrimitives.ReadUInt32BigEndian(hSpan.Slice(56, 4));
        UInt32 nColors = BinaryPrimitives.ReadUInt32BigEndian(hSpan.Slice(76, 4));

        if (fileVersion != 7 || bpp != 32 || pixW < 320 || pixH < 240 || headerSize < 100 || headerSize > 65536)
        {
            NativeLinuxInterop.Close(fd);
            return;
        }

        Int64 pixOff = headerSize + (nColors * 12L);
        Int64 totalLen = pixOff + ((Int64)pixH * bytesPerLine);
        if (totalLen <= pixOff || totalLen > 64L * 1024L * 1024L)
        {
            NativeLinuxInterop.Close(fd);
            return;
        }

        void* mapped = NativeLinuxInterop.Mmap(
            null,
            (UIntPtr)totalLen,
            NativeLinuxInterop.PROT_READ,
            NativeLinuxInterop.MAP_SHARED,
            fd,
            IntPtr.Zero);
        if (mapped == (void*)-1 || mapped == null)
        {
            NativeLinuxInterop.Close(fd);
            return;
        }

        _xvfbFd = fd;
        _xvfbMap = (IntPtr)mapped;
        _xvfbMapLen = (UIntPtr)totalLen;
        _xvfbWidth = (Int32)pixW;
        _xvfbHeight = (Int32)pixH;
        _xvfbStride = (Int32)bytesPerLine;
        _xvfbPixelOffset = pixOff;
        _xvfbSwapRb = redMask == 0x000000FFU;
    }

    private unsafe UInt64 ComputeXvfbHash(Byte* pixBase, Int32 stride, Int32 w, Int32 h)
    {
        UInt64 hash = 14695981039346656037UL;
        Int32 hashRowStep = Math.Max(1, h / 48);
        Int32 hashColStep = Math.Max(1, w / 32);
        for (Int32 y = 0; y < h; y += hashRowStep)
        {
            UInt32* sRow = (UInt32*)(pixBase + ((Int64)y * stride));
            for (Int32 x = 0; x < w; x += hashColStep)
            {
                hash = (hash ^ sRow[x]) * 1099511628211UL;
            }
        }

        // Also sample last row to catch bottom-of-viewport partial writes immediately
        UInt32* lastRow = (UInt32*)(pixBase + ((Int64)(h - 1) * stride));
        for (Int32 x = 0; x < w; x += hashColStep)
        {
            hash = (hash ^ lastRow[x]) * 1099511628211UL;
        }

        return hash;
    }

    private unsafe Boolean ReadXvfbViewport()
    {
        Byte* map = (Byte*)_xvfbMap;
        if (map == null) return false;
        Single rScale = ComputeRenderScale(_vpW);
        Int32 targetW = Math.Clamp((Int32)MathF.Round(_vpW * rScale), 160, _xvfbWidth);
        Int32 targetH = Math.Clamp((Int32)MathF.Round(_vpH * rScale), 120, _xvfbHeight);
        Int32 w = Math.Min(targetW, _xvfbWidth);
        Int32 h = Math.Min(targetH, _xvfbHeight);
        if (w <= 0 || h <= 0) return false;

        Byte* pixBase = map + _xvfbPixelOffset;
        Int32 stride = _xvfbStride;

        // Pass 1: ultra-fast 48x32 stride hash directly over mmap'd Xvfb RAM (<0.02 ms when idle!)
        UInt64 hash = ComputeXvfbHash(pixBase, stride, w, h);
        if (hash == _lastFrameHash && _latestFrame is not null && _latestFrame.Width == w && _latestFrame.Height == h)
        {
            return false;
        }

        // Pass 2: zero-allocation triple-buffered glibc NEON memcpy (~1.0 ms for 810x1299!)
        // plus anti-tear quiescence re-check if Chromium was mid-PutImage during our copy.
        Int32 totalPx = w * h;
        Int32 slot = _frameRingWriteIdx;
        RgbaImage? dstImg = _frameRing[slot];
        if (dstImg is null || dstImg.Width != w || dstImg.Height != h || dstImg.Pixels.Length != totalPx)
        {
            dstImg = new RgbaImage(w, h, new UInt32[totalPx]);
            _frameRing[slot] = dstImg;
        }

        _frameRingWriteIdx = (slot + 1) % _frameRing.Length;
        Int64 rowBytes = (Int64)w * 4L;

        for (Int32 attempt = 0; attempt < 2; attempt++)
        {
            fixed (UInt32* dstBase = dstImg.Pixels)
            {
                if (!_xvfbSwapRb)
                {
                    if (stride == rowBytes)
                    {
                        Buffer.MemoryCopy(pixBase, dstBase, rowBytes * h, rowBytes * h);
                    }
                    else
                    {
                        for (Int32 y = 0; y < h; y++)
                        {
                            Buffer.MemoryCopy(pixBase + ((Int64)y * stride), dstBase + (y * w), rowBytes, rowBytes);
                        }
                    }
                }
                else
                {
                    for (Int32 y = 0; y < h; y++)
                    {
                        Byte* srcBytes = pixBase + ((Int64)y * stride);
                        UInt32* dstRow = dstBase + (y * w);
                        for (Int32 x = 0; x < w; x++)
                        {
                            Int32 bOff = x * 4;
                            dstRow[x] = 0xFF000000U
                                | ((UInt32)srcBytes[bOff] << 16)
                                | ((UInt32)srcBytes[bOff + 1] << 8)
                                | srcBytes[bOff + 2];
                        }
                    }
                }
            }

            UInt64 postHash = ComputeXvfbHash(pixBase, stride, w, h);
            if (postHash == hash)
            {
                break;
            }

            // Chromium was mid-write while we copied — wait 2 ms for XShmPutImage to settle and grab the clean frame!
            hash = postHash;
            Thread.Sleep(2);
        }

        _lastFrameHash = hash;
        dstImg.IsVolatileStream = true;
        dstImg.ContentVersion = hash;
        lock (_frameLock)
        {
            _latestFrame = dstImg;
        }

        return true;
    }

    private unsafe void CloseXvfbHandle()
    {
        if (_xvfbMap != IntPtr.Zero)
        {
            try { _ = NativeLinuxInterop.Munmap((void*)_xvfbMap, _xvfbMapLen); } catch { }
            _xvfbMap = IntPtr.Zero;
            _xvfbMapLen = UIntPtr.Zero;
        }

        if (_xvfbFd >= 0)
        {
            try { _ = NativeLinuxInterop.Close(_xvfbFd); } catch { }
            _xvfbFd = -1;
        }
    }

    public void StopDaemon()
    {
        try
        {
            if (File.Exists(StopperPath))
            {
                ProcessStartInfo psi = new("/bin/sh", StopperPath) { UseShellExecute = false };
                using Process? p = Process.Start(psi);
                p?.WaitForExit(1500);
            }
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _cts.Cancel(); } catch { }
        FailAllPending();
        try { _ws?.Dispose(); } catch { }
        CloseXvfbHandle();
        try { _cts.Dispose(); } catch { }
    }
}
