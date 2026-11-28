using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using LUMOS.Core;

namespace LUMOS.Shell;

/// <summary>
/// Pure .NET 11 NativeAOT controller for the embedded WPE WebKit 2.48 engine.
/// Uses the same hardware-agnostic GPU/software rendering policy as the LUMOS shell:
///  - Reads native BGRA8888 frames directly from /dev/shm/lumos-wpe.fb via lock-free seqlock mmap
///    into a zero-allocation triple buffer.
///  - Communicates over a persistent Unix domain socket (/tmp/lumos-wpe.sock).
///  - Uses OpenGL ES / EGL automatically on any device with a hardware DRM GPU, and falls back
///    cleanly to direct SHM software rendering on GPU-less devices and emulators.
/// </summary>
internal sealed class LumosWpeEngine : ILumosWebEngine
{
    public const String LauncherPath = "/opt/wpo/bin/wpo-wpe-start";
    public const String StopperPath = "/opt/wpo/bin/wpo-wpe-stop";
    public const String DefaultSocketPath = "/tmp/lumos-wpe.sock";
    public const String DefaultFbPath = "/dev/shm/lumos-wpe.fb";
    public const UInt32 FbMagic = 0x57504531U; // 'WPE1'
    public const Int32 FbHeaderBytes = 64;
    public const Int32 FbMaxDim = 1920;
    public const Int64 FbTotalBytes = FbHeaderBytes + ((Int64)FbMaxDim * FbMaxDim * 4L);

    private readonly String _socketPath;
    private readonly String _fbPath;
    private readonly Object _frameLock = new();
    private readonly Object _fbLock = new();
    private readonly Object _sendLock = new();
    private readonly Object _scrollLock = new();
    private readonly CancellationTokenSource _cts = new();

    private Socket? _sock;
    private NetworkStream? _stream;
    private StreamWriter? _writer;
    private volatile Boolean _disposed;
    private volatile Boolean _frameLoopStarted;

    // Shared-memory seqlock mmap reader + triple-buffered zero-alloc frames
    private Int32 _fbFd = -1;
    private IntPtr _fbMap = IntPtr.Zero;
    private UIntPtr _fbMapLen;
    private UInt32 _lastFrameSeq;
    private UInt32 _lastFrameFlags;
    private readonly RgbaImage?[] _frameRing = new RgbaImage?[3];
    private Int32 _frameRingWriteIdx;
    private RgbaImage? _latestFrame;
    private Int64 _lastInteractionMs;

    // Coalesced smooth scroll pump
    private Double _scrollAccDx;
    private Double _scrollAccDy;
    private Int32 _scrollPhysX;
    private Int32 _scrollPhysY;
    private Boolean _scrollPumpActive;

    // Viewport & navigation state
    private volatile Int32 _vpW = 1080;
    private volatile Int32 _vpH = 1732;
    private Single _dpr = 2.70f;
    private Boolean _desktopMode;
    private Boolean _darkWebMode;
    private String _rendererName = "SHM-Skia";
    private String _lastCommittedUrl = String.Empty;
    private String _pendingInitialUrl = String.Empty;
    private String _lastDiagText = String.Empty;
    private Int32 _lastSelPhysX = 540;
    private Int32 _lastSelPhysY = 500;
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
    private volatile Int32 _findMatchCount;
    private volatile Int32 _findActiveIndex;

    public Boolean IsReady => _isReady;
    public Boolean IsStarting => _isStarting;
    public Boolean IsLoading => _isLoading;
    public Int32 LoadProgressPct => _loadProgressPct;
    public Boolean CanGoBack => _canGoBack;
    public Boolean CanGoForward => _canGoForward;
    public Boolean EditableFocused => _editableFocused;
    public Boolean Dirty { get => _dirty; set => _dirty = value; }
    public UInt32 FrameSequence => Volatile.Read(ref _lastFrameSeq);
    public Int32 FindMatchCount => _findMatchCount;
    public Int32 FindActiveIndex => _findActiveIndex;

    public String CurrentUrl { get; private set; } = "https://www.google.nl";
    public String CurrentTitle { get; private set; } = "Google";
    public String StatusMessage { get; private set; } = String.Empty;
    public String ErrorMessage { get; private set; } = String.Empty;
    public String ActiveTargetId { get; private set; } = "1";
    public String EngineLabel => $"WPE WebKit 2.48 ({_rendererName})";
    public List<ChromiumTabInfo> Tabs { get; } = [];

    public BrowserJsDialog? PendingDialog => Volatile.Read(ref _pendingDialog);
    public BrowserSelectionInfo? ActiveSelection => Volatile.Read(ref _activeSelection);
    public Boolean DesktopMode => _desktopMode;
    public Boolean DarkWebMode => _darkWebMode;

    public Action<String, String>? OnPageVisited { get; set; }
    public Action<String>? OnDownloadCompleted { get; set; }

    public LumosWpeEngine(String socketPath = DefaultSocketPath, String fbPath = DefaultFbPath)
    {
        _socketPath = socketPath;
        _fbPath = fbPath;
    }

    public static Boolean IsRuntimeInstalled()
    {
        return File.Exists(LauncherPath) &&
               (File.Exists("/data/wpo-wpe.squashfs") || File.Exists("/opt/wpe/usr/local/bin/wpo-wpe-bridge"));
    }

    public static Boolean IsDaemonAlive()
    {
        if (!File.Exists(DefaultSocketPath)) return false;
        try
        {
            if (File.Exists("/tmp/lumos-wpe.pid") &&
                Int32.TryParse(File.ReadAllText("/tmp/lumos-wpe.pid").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 pid) &&
                pid > 1)
            {
                String statPath = $"/proc/{pid}/stat";
                if (!File.Exists(statPath)) return false;
                String stat = File.ReadAllText(statPath);
                Int32 closeIdx = stat.LastIndexOf(')');
                return !(closeIdx > 0 && closeIdx + 2 < stat.Length && stat[closeIdx + 2] == 'Z');
            }
        }
        catch { }

        return false;
    }

    private static Int32 _prewarmInFlight;

    /// <summary>
    /// Silently pre-warms and keeps the WPE WebKit bridge alive in the background so opening Browser is instant
    /// with zero visible engine startup or reconnection delay.
    /// </summary>
    public static void EnsurePrewarmedInBackground(Int32 vpW, Int32 vpH, Single dpr)
    {
        if (!OperatingSystem.IsLinux() || !IsRuntimeInstalled() || IsDaemonAlive()) return;
        if (Interlocked.CompareExchange(ref _prewarmInFlight, 1, 0) != 0) return;

        _ = Task.Run(() =>
        {
            try
            {
                Single effDpr = Math.Clamp(dpr, 1.0f, 4.5f);
                Single rScale = ComputeRenderScale(Math.Clamp(vpW, 240, 1920), hasGpu: Directory.Exists("/dev/dri") && File.Exists("/dev/dri/renderD128"));
                Int32 cssW = Math.Clamp((Int32)MathF.Round(Math.Clamp(vpW, 240, 1920) / effDpr), 240, 1280);
                Int32 cssH = Math.Clamp((Int32)MathF.Round(Math.Clamp(vpH, 160, 1920) / effDpr), 160, 1280);
                Single bScale = Math.Clamp(effDpr * rScale, 1.0f, 3.0f);
                if (cssW * bScale > FbMaxDim) bScale = (Single)FbMaxDim / cssW;
                if (cssH * bScale > FbMaxDim) bScale = (Single)FbMaxDim / cssH;

                ProcessStartInfo psi = CreateLauncherStartInfo("about:blank", cssW, cssH, bScale);
                using Process? p = Process.Start(psi);
                p?.WaitForExit(15000);
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _prewarmInFlight, 0);
            }
        });
    }

    private static ProcessStartInfo CreateLauncherStartInfo(String targetUrl, Int32 cssW, Int32 cssH, Single bScale)
    {
        ProcessStartInfo psi = new("/bin/sh")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        psi.Environment["WEBKIT_NICOSIA_PAINTING_THREADS"] = "2";
        psi.Environment["WPO_WPE_CACHE"] = "/data/lumos/wpe-cache";
        psi.ArgumentList.Add(LauncherPath);
        psi.ArgumentList.Add(targetUrl);
        psi.ArgumentList.Add(cssW.ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add(cssH.ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add(bScale.ToString("0.00", CultureInfo.InvariantCulture));
        return psi;
    }

    /// <summary>
    /// Tunes backing resolution dynamically so high-DPI mobile screens avoid stalling on redundant pixels:
    ///   - >= 900 px wide (e.g. 1080p): 0.625x GPU (2.56x fewer readback pixels) / 0.50x SHM (exact 1:2)
    ///   - >= 680 px wide (e.g. 720p):  0.75x GPU / 0.60x SHM
    ///   - &lt; 680 px wide (e.g. 480p):   1.00x GPU / 0.75x SHM
    /// </summary>
    internal static Single ComputeRenderScale(Int32 vpW, Boolean hasGpu)
    {
        if (vpW >= 900) return hasGpu ? 0.625f : 0.50f;
        if (vpW >= 680) return hasGpu ? 0.75f : 0.60f;
        return 1.0f;
    }

    private Single EffectiveDpr() => _desktopMode ? MathF.Max(1.0f, _vpW / 980.0f) : _dpr;

    private (Int32 CssW, Int32 CssH, Single BridgeScale) ComputeBridgeGeometry()
    {
        Boolean hasGpu = _rendererName.StartsWith("GPU:", StringComparison.OrdinalIgnoreCase);
        Single effDpr = EffectiveDpr();
        Single rScale = ComputeRenderScale(_vpW, hasGpu);
        Int32 cssW = Math.Clamp((Int32)MathF.Round(_vpW / effDpr), 240, 1280);
        Int32 cssH = Math.Clamp((Int32)MathF.Round(_vpH / effDpr), 160, 1280);
        Single bridgeScale = Math.Clamp(effDpr * rScale, 1.0f, 3.0f);
        if (cssW * bridgeScale > FbMaxDim) bridgeScale = (Single)FbMaxDim / cssW;
        if (cssH * bridgeScale > FbMaxDim) bridgeScale = (Single)FbMaxDim / cssH;
        return (cssW, cssH, bridgeScale);
    }

    public void Start(String initialUrl, Int32 vpW, Int32 vpH, Single dpr)
    {
        _vpW = Math.Clamp(vpW, 240, 1920);
        _vpH = Math.Clamp(vpH, 160, 1920);
        _dpr = Math.Clamp(dpr, 1.0f, 4.5f);
        CurrentUrl = initialUrl;
        _pendingInitialUrl = initialUrl;
        _isStarting = true;
        _isLoading = true;
        _loadProgressPct = 15;
        ErrorMessage = String.Empty;
        StatusMessage = String.Empty;
        _dirty = true;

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
        if (!_dirty) return false;
        _dirty = false;
        return true;
    }

    private async Task BootstrapLoopAsync(String initialUrl, CancellationToken token)
    {
        try
        {
            if (!IsRuntimeInstalled())
            {
                ErrorMessage = "Web engine is not installed on this device.";
                _isStarting = false;
                _isLoading = false;
                _dirty = true;
                return;
            }

            (Int32 cssW, Int32 cssH, Single bScale) = ComputeBridgeGeometry();
            Boolean reusedBridge = await TryConnectSocketAsync(token).ConfigureAwait(false);
            if (!reusedBridge)
            {
                ProcessStartInfo psi = CreateLauncherStartInfo(initialUrl, cssW, cssH, bScale);
                using Process? proc = Process.Start(psi);
                if (proc is not null)
                {
                    await proc.WaitForExitAsync(token).ConfigureAwait(false);
                }

                Boolean connected = false;
                for (Int32 i = 0; i < 200 && !token.IsCancellationRequested; i++)
                {
                    if (await TryConnectSocketAsync(token).ConfigureAwait(false))
                    {
                        connected = true;
                        break;
                    }

                    await Task.Delay(60, token).ConfigureAwait(false);
                }

                if (!connected)
                {
                    ErrorMessage = "Unable to load web page. Tap Retry to try again.";
                    _isStarting = false;
                    _isLoading = false;
                    _dirty = true;
                    return;
                }
            }

            SendLine($"RESIZE {cssW} {cssH} {bScale.ToString("0.00", CultureInfo.InvariantCulture)}");
            if (reusedBridge && !String.IsNullOrWhiteSpace(initialUrl) &&
                !String.Equals(initialUrl.TrimEnd('/'), LumosUrlHelper.DefaultHomeUrl.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
            {
                _pendingInitialUrl = String.Empty;
                SendLine($"NAV {initialUrl}");
            }
            SendLine("PING");

            _isReady = true;
            _isStarting = false;
            _dirty = true;

            if (!_frameLoopStarted)
            {
                _frameLoopStarted = true;
                _ = Task.Run(() => FrameCaptureLoopAsync(token), token);
            }

            await ReadSocketLoopAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Unable to load web page: {ex.Message}";
            _isStarting = false;
            _isLoading = false;
            _dirty = true;
        }
    }

    private async Task<Boolean> TryConnectSocketAsync(CancellationToken token)
    {
        if (!File.Exists(_socketPath)) return false;
        Socket? sock = null;
        try
        {
            sock = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await sock.ConnectAsync(new UnixDomainSocketEndPoint(_socketPath), token).ConfigureAwait(false);
            NetworkStream stream = new(sock, ownsSocket: true);
            StreamWriter writer = new(stream, new UTF8Encoding(false), 1024, leaveOpen: true) { NewLine = "\n", AutoFlush = true };
            lock (_sendLock)
            {
                _writer = writer;
                _stream = stream;
                _sock = sock;
            }
            return true;
        }
        catch
        {
            try { sock?.Dispose(); } catch { }
            return false;
        }
    }

    private void SendLine(String line)
    {
        if (_disposed || String.IsNullOrEmpty(line)) return;
        String clean = line.Replace('\r', ' ').Replace('\n', ' ');
        lock (_sendLock)
        {
            try
            {
                _writer?.WriteLine(clean);
            }
            catch
            {
                // Read loop handles disconnect & recovery cleanly.
            }
        }
    }

    private async Task ReadSocketLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested && !_disposed)
        {
            NetworkStream? st;
            lock (_sendLock) { st = _stream; }
            if (st is null) break;

            try
            {
                using StreamReader reader = new(st, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
                while (!token.IsCancellationRequested && !_disposed)
                {
                    String? line = await reader.ReadLineAsync(token).ConfigureAwait(false);
                    if (line is null) break;
                    ProcessBridgeEvent(line);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch
            {
                // Transient disconnect -> auto-reconnect below.
            }

            if (_disposed || token.IsCancellationRequested) return;
            CloseSocketHandles();
            CloseFbHandle();
            _lastFrameSeq = 0;

            // Silently recover the bridge in the background without flashing any technical reconnect message
            await Task.Delay(150, token).ConfigureAwait(false);
            if (!await TryConnectSocketAsync(token).ConfigureAwait(false))
            {
                (Int32 cw, Int32 ch, Single sc) = ComputeBridgeGeometry();
                String recoverUrl = String.IsNullOrWhiteSpace(CurrentUrl) || CurrentUrl.Equals("about:blank", StringComparison.OrdinalIgnoreCase)
                    ? LumosUrlHelper.DefaultHomeUrl
                    : CurrentUrl;
                try
                {
                    ProcessStartInfo psi = CreateLauncherStartInfo(recoverUrl, cw, ch, sc);
                    using Process? p = Process.Start(psi);
                    if (p is not null) await p.WaitForExitAsync(token).ConfigureAwait(false);
                }
                catch { }

                for (Int32 r = 0; r < 80 && !token.IsCancellationRequested; r++)
                {
                    if (await TryConnectSocketAsync(token).ConfigureAwait(false)) break;
                    await Task.Delay(80, token).ConfigureAwait(false);
                }
            }

            if (_stream is not null)
            {
                _isReady = true;
                (Int32 cw, Int32 ch, Single sc) = ComputeBridgeGeometry();
                SendLine($"RESIZE {cw} {ch} {sc.ToString("0.00", CultureInfo.InvariantCulture)}");
                SendLine("PING");
                _dirty = true;
            }
        }
    }

    internal void ProcessBridgeEvent(String line)
    {
        if (String.IsNullOrEmpty(line)) return;
        String[] parts = line.Split('\t');
        String cmd = parts[0];

        switch (cmd)
        {
            case "STATE":
                // STATE <tabId> <isLoading> <progress> <canBack> <canFwd> <renderer> <url> <title>
                if (parts.Length >= 8)
                {
                    ActiveTargetId = parts[1];
                    Boolean wasLoading = _isLoading;
                    _isLoading = parts[2] == "1";
                    if (Int32.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 pct))
                    {
                        _loadProgressPct = Math.Clamp(pct, 0, 100);
                    }
                    _canGoBack = parts[4] == "1";
                    _canGoForward = parts[5] == "1";
                    if (!String.IsNullOrWhiteSpace(parts[6]))
                    {
                        Boolean prevGpu = _rendererName.StartsWith("GPU:", StringComparison.OrdinalIgnoreCase);
                        _rendererName = parts[6];
                        Boolean nowGpu = _rendererName.StartsWith("GPU:", StringComparison.OrdinalIgnoreCase);
                        if (prevGpu != nowGpu && _isReady)
                        {
                            (Int32 cw, Int32 ch, Single sc) = ComputeBridgeGeometry();
                            SendLine($"RESIZE {cw} {ch} {sc.ToString("0.00", CultureInfo.InvariantCulture)}");
                        }
                    }

                    String url = parts[7];
                    String title = parts.Length >= 9 ? parts[8] : String.Empty;
                    Boolean isPrewarmBlank = String.IsNullOrWhiteSpace(url) ||
                                             url.Equals("about:blank", StringComparison.OrdinalIgnoreCase);
                    if (isPrewarmBlank && !String.IsNullOrWhiteSpace(_pendingInitialUrl))
                    {
                        String targetNav = _pendingInitialUrl;
                        _pendingInitialUrl = String.Empty;
                        CurrentUrl = targetNav;
                        _isLoading = true;
                        _loadProgressPct = 20;
                        SendLine($"NAV {targetNav}");
                    }
                    else
                    {
                        if (!isPrewarmBlank)
                        {
                            _pendingInitialUrl = String.Empty;
                            CurrentUrl = url;
                        }
                        if (!String.IsNullOrEmpty(title)) CurrentTitle = title;
                    }

                    if (wasLoading && !_isLoading && !String.IsNullOrEmpty(CurrentUrl) &&
                        !String.Equals(_lastCommittedUrl, CurrentUrl, StringComparison.Ordinal))
                    {
                        _lastCommittedUrl = CurrentUrl;
                        OnPageVisited?.Invoke(String.IsNullOrWhiteSpace(CurrentTitle) ? CurrentUrl : CurrentTitle, CurrentUrl);
                    }
                    _dirty = true;
                }
                break;

            case "TABS":
                // TABS <id|active|url|title> ...
                List<ChromiumTabInfo> nextTabs = [];
                for (Int32 i = 1; i < parts.Length; i++)
                {
                    String[] f = parts[i].Split('|', 4);
                    if (f.Length >= 4 && !String.IsNullOrEmpty(f[0]))
                    {
                        String tUrl = f[2];
                        String tTitle = String.IsNullOrWhiteSpace(f[3]) ? tUrl : f[3];
                        nextTabs.Add(new ChromiumTabInfo(f[0], tTitle, tUrl, String.Empty));
                        if (f[1] == "1") ActiveTargetId = f[0];
                    }
                }
                if (nextTabs.Count > 0)
                {
                    lock (Tabs)
                    {
                        Tabs.Clear();
                        Tabs.AddRange(nextTabs);
                    }
                    _dirty = true;
                }
                break;

            case "EDITABLE":
                if (parts.Length >= 2)
                {
                    Boolean ed = parts[1] == "1";
                    if (ed != _editableFocused)
                    {
                        _editableFocused = ed;
                        _dirty = true;
                    }
                }
                break;

            case "FIND":
                if (parts.Length >= 2 && Int32.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 cnt))
                {
                    _findMatchCount = Math.Max(0, cnt);
                    _findActiveIndex = cnt > 0 ? 1 : 0;
                    _dirty = true;
                }
                break;

            case "DIALOG":
                if (parts.Length >= 3)
                {
                    String dtype = parts[1];
                    String msg = parts[2];
                    String def = parts.Length >= 4 ? parts[3] : String.Empty;
                    Volatile.Write(ref _pendingDialog, new BrowserJsDialog(dtype, msg, def));
                    _dirty = true;
                }
                break;

            case "SEL":
                if (parts.Length >= 2)
                {
                    ParseSelectionPayload(parts[1]);
                }
                break;

            case "DIAG":
                if (parts.Length >= 2)
                {
                    _lastDiagText = parts[1];
                }
                break;
        }
    }

    private void ParseSelectionPayload(String jsonPayload)
    {
        if (String.IsNullOrWhiteSpace(jsonPayload)) return;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(jsonPayload);
            JsonElement root = doc.RootElement;
            String text = root.TryGetProperty("text", out JsonElement tE) ? (tE.GetString() ?? String.Empty).Trim() : String.Empty;
            String linkUrl = root.TryGetProperty("linkUrl", out JsonElement luE) ? (luE.GetString() ?? String.Empty).Trim() : String.Empty;
            String linkText = root.TryGetProperty("linkText", out JsonElement ltE) ? (ltE.GetString() ?? String.Empty).Trim() : String.Empty;
            Boolean editable = root.TryGetProperty("editable", out JsonElement edE) && edE.ValueKind == JsonValueKind.True;
            Single effDpr = EffectiveDpr();
            Double topCss = root.TryGetProperty("top", out JsonElement topE) && topE.TryGetDouble(out Double td) ? td : (_lastSelPhysY / effDpr);
            Double botCss = root.TryGetProperty("bottom", out JsonElement botE) && botE.TryGetDouble(out Double bd) ? bd : (_lastSelPhysY / effDpr) + 20.0;

            if (String.IsNullOrEmpty(text) && String.IsNullOrEmpty(linkUrl) && !editable) return;

            Int32 topPhys = Math.Clamp((Int32)Math.Round(topCss * effDpr), 0, _vpH);
            Int32 botPhys = Math.Clamp((Int32)Math.Round(botCss * effDpr), topPhys, _vpH);
            Volatile.Write(ref _activeSelection, new BrowserSelectionInfo(text, linkUrl, linkText, editable, _lastSelPhysX, topPhys, botPhys));
            _dirty = true;
        }
        catch { }
    }

    // =========================================================================
    // PUBLIC BROWSER ACTIONS
    // =========================================================================

    public void Navigate(String url)
    {
        CurrentUrl = url;
        _isLoading = true;
        _loadProgressPct = 15;
        _editableFocused = false;
        _findMatchCount = 0;
        _findActiveIndex = 0;
        Volatile.Write(ref _activeSelection, null);
        Volatile.Write(ref _pendingDialog, null);
        _dirty = true;
        SendLine($"NAV {url}");
    }

    public void Reload()
    {
        if (!_isReady && !String.IsNullOrEmpty(ErrorMessage))
        {
            Start(CurrentUrl, _vpW, _vpH, _dpr);
            return;
        }

        _isLoading = true;
        _loadProgressPct = 15;
        Volatile.Write(ref _activeSelection, null);
        _dirty = true;
        try { LumosWifiManager.SyncChrootDns(LumosWifiManager.ReadSnapshot().DnsServer); } catch { }
        SendLine("RELOAD");
    }

    public void StopLoading()
    {
        _isLoading = false;
        _loadProgressPct = 100;
        _dirty = true;
        SendLine("STOP");
    }

    public void GoBack() => SendLine("BACK");

    public void GoForward() => SendLine("FWD");

    public void ResizeViewport(Int32 physW, Int32 physH, Single dpr)
    {
        Int32 cw = Math.Clamp(physW, 240, 1920);
        Int32 ch = Math.Clamp(physH, 160, 1920);
        Single cd = Math.Clamp(dpr, 1.0f, 4.5f);
        if (cw == _vpW && ch == _vpH && MathF.Abs(cd - _dpr) < 0.02f) return;
        _vpW = cw;
        _vpH = ch;
        _dpr = cd;
        if (_isReady)
        {
            (Int32 viewW, Int32 viewH, Single sc) = ComputeBridgeGeometry();
            SendLine($"RESIZE {viewW} {viewH} {sc.ToString("0.00", CultureInfo.InvariantCulture)}");
        }
    }

    public void SetDesktopMode(Boolean desktop)
    {
        if (_desktopMode == desktop) return;
        _desktopMode = desktop;
        _dirty = true;
        (Int32 viewW, Int32 viewH, Single sc) = ComputeBridgeGeometry();
        SendLine($"RESIZE {viewW} {viewH} {sc.ToString("0.00", CultureInfo.InvariantCulture)}");
        SendLine($"DESKTOP {(desktop ? 1 : 0)}");
    }

    public void SetDarkWebMode(Boolean enabled)
    {
        if (_darkWebMode == enabled) return;
        _darkWebMode = enabled;
        _dirty = true;
        SendLine($"DARK {(enabled ? 1 : 0)}");
    }

    public void ResolveJsDialog(Boolean accept, String? promptText = null)
    {
        BrowserJsDialog? dlg = Interlocked.Exchange(ref _pendingDialog, null);
        _dirty = true;
        if (dlg is null) return;
        String safeText = (promptText ?? String.Empty).Replace('\r', ' ').Replace('\n', ' ');
        SendLine($"DIALOG_REPLY {(accept ? 1 : 0)} {safeText}");
    }

    public void ClearBrowsingData() => SendLine("CLEAR_DATA");

    public void FindInPage(String query)
    {
        if (!_isReady) return;
        String clean = query.Trim();
        if (String.IsNullOrEmpty(clean))
        {
            ClearFindInPage();
            return;
        }
        SendLine($"FIND {clean}");
    }

    public void FindStep(Int32 delta)
    {
        if (!_isReady || _findMatchCount <= 0) return;
        if (delta >= 0)
        {
            _findActiveIndex = (_findActiveIndex % _findMatchCount) + 1;
            SendLine("FIND_NEXT");
        }
        else
        {
            _findActiveIndex = _findActiveIndex <= 1 ? _findMatchCount : (_findActiveIndex - 1);
            SendLine("FIND_PREV");
        }
        _dirty = true;
    }

    public void ClearFindInPage()
    {
        _findMatchCount = 0;
        _findActiveIndex = 0;
        Volatile.Write(ref _activeSelection, null);
        _dirty = true;
        if (_isReady) SendLine("FIND_CLEAR");
    }

    public void TriggerLongPressSelection(Int32 physX, Int32 physY)
    {
        if (!_isReady) return;
        Volatile.Write(ref _lastInteractionMs, Environment.TickCount64);
        _lastSelPhysX = physX;
        _lastSelPhysY = physY;
        Single effDpr = EffectiveDpr();
        Int32 cx = Math.Clamp((Int32)Math.Round(physX / effDpr), 0, (Int32)Math.Ceiling(_vpW / effDpr));
        Int32 cy = Math.Clamp((Int32)Math.Round(physY / effDpr), 0, (Int32)Math.Ceiling(_vpH / effDpr));
        SendLine($"SEL_WORD {cx} {cy}");
    }

    public void ExpandSelection()
    {
        if (!_isReady) return;
        Volatile.Write(ref _lastInteractionMs, Environment.TickCount64);
        SendLine("SEL_EXPAND");
    }

    public void SelectAllText()
    {
        if (!_isReady) return;
        Volatile.Write(ref _lastInteractionMs, Environment.TickCount64);
        SendLine("SEL_ALL");
    }

    public void ClearSelection()
    {
        Volatile.Write(ref _activeSelection, null);
        _dirty = true;
        if (_isReady) SendLine("SEL_CLEAR");
    }

    public void SendTap(Int32 physX, Int32 physY)
    {
        if (!_isReady) return;
        Volatile.Write(ref _lastInteractionMs, Environment.TickCount64);
        Volatile.Write(ref _activeSelection, null);
        (Int32 cssW, Int32 cssH, Single bScale) = ComputeBridgeGeometry();
        Int32 devW = Math.Max(1, (Int32)MathF.Round(cssW * bScale));
        Int32 devH = Math.Max(1, (Int32)MathF.Round(cssH * bScale));
        Int32 tx = Math.Clamp((Int32)Math.Round((physX * (Double)devW) / Math.Max(1, _vpW)), 0, devW - 1);
        Int32 ty = Math.Clamp((Int32)Math.Round((physY * (Double)devH) / Math.Max(1, _vpH)), 0, devH - 1);
        SendLine($"TAP {tx} {ty}");
    }

    public void SendScroll(Int32 physX, Int32 physY, Int32 wheelDeltaX, Int32 wheelDeltaY)
    {
        if (!_isReady || (wheelDeltaX == 0 && wheelDeltaY == 0)) return;
        Volatile.Write(ref _lastInteractionMs, Environment.TickCount64);
        Boolean dispatchImmediate = false;
        Int32 immPx = 0;
        Int32 immPy = 0;
        Double immDx = 0;
        Double immDy = 0;
        lock (_scrollLock)
        {
            _scrollPhysX = Math.Clamp(physX, 8, Math.Max(8, _vpW - 8));
            _scrollPhysY = Math.Clamp(physY, 8, Math.Max(8, _vpH - 8));
            if (!_scrollPumpActive)
            {
                // Dispatch the first scroll delta immediately (0 ms threadpool lag!) and pace follow-ups at 60 Hz
                _scrollPumpActive = true;
                dispatchImmediate = true;
                immPx = _scrollPhysX;
                immPy = _scrollPhysY;
                immDx = wheelDeltaX;
                immDy = wheelDeltaY;
            }
            else
            {
                _scrollAccDx += wheelDeltaX;
                _scrollAccDy += wheelDeltaY;
            }
        }

        if (dispatchImmediate)
        {
            DispatchScrollCommand(immPx, immPy, immDx, immDy);
            _ = Task.Run(FlushScrollLoopAsync);
        }
    }

    private void DispatchScrollCommand(Int32 px, Int32 py, Double rawDx, Double rawDy)
    {
        (Int32 cssW, Int32 cssH, Single bScale) = ComputeBridgeGeometry();
        Int32 devW = Math.Max(1, (Int32)MathF.Round(cssW * bScale));
        Int32 devH = Math.Max(1, (Int32)MathF.Round(cssH * bScale));
        Int32 sx = Math.Clamp((Int32)Math.Round((px * (Double)devW) / Math.Max(1, _vpW)), 0, devW - 1);
        Int32 sy = Math.Clamp((Int32)Math.Round((py * (Double)devH) / Math.Max(1, _vpH)), 0, devH - 1);
        Single effDpr = EffectiveDpr();
        // WPE smooth axis_2d uses Wayland/WebKit direction (negative y_axis scrolls page down)
        Double dx = -(rawDx / effDpr);
        Double dy = -(rawDy / effDpr);
        SendLine($"SCROLL {sx} {sy} {dx.ToString("0.##", CultureInfo.InvariantCulture)} {dy.ToString("0.##", CultureInfo.InvariantCulture)}");
    }

    private async Task FlushScrollLoopAsync()
    {
        try
        {
            while (!_cts.Token.IsCancellationRequested)
            {
                await Task.Delay(16, _cts.Token).ConfigureAwait(false);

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

                DispatchScrollCommand(px, py, rawDx, rawDy);
            }
        }
        catch
        {
            lock (_scrollLock) { _scrollPumpActive = false; }
        }
    }

    public void SendInsertText(String text)
    {
        if (!_isReady || String.IsNullOrEmpty(text)) return;
        Volatile.Write(ref _lastInteractionMs, Environment.TickCount64);
        SendLine($"TEXT {text}");
    }

    public void SendSpecialKey(String key, String code, Int32 vk, String? commitText = null)
    {
        if (!_isReady) return;
        Volatile.Write(ref _lastInteractionMs, Environment.TickCount64);
        if (key == "Backspace")
        {
            SendLine("BACKSPACE");
        }
        else if (key == "Enter")
        {
            _editableFocused = false;
            _dirty = true;
            SendLine("ENTER");
        }
    }

    public void BlurActiveElement()
    {
        _editableFocused = false;
        _dirty = true;
        if (_isReady) SendLine("BLUR");
    }

    public void CreateNewTab(String url) => SendLine($"NEW_TAB {url}");

    public void SwitchTab(String targetId) => SendLine($"SWITCH_TAB {targetId}");

    public void CloseTab(String targetId) => SendLine($"CLOSE_TAB {targetId}");

    public void CloseAllTabsExceptNew(String homeUrl) => SendLine($"CLOSE_ALL {homeUrl}");

    public async Task<String> DumpDiagnosticsAsync()
    {
        if (_isReady)
        {
            SendLine("DIAG");
            await Task.Delay(120).ConfigureAwait(false);
        }

        StringBuilder sb = new();
        sb.AppendLine($"WPE_READY: {_isReady}  LOADING: {_isLoading} ({_loadProgressPct}%)  RENDERER: {_rendererName}  ERROR: '{ErrorMessage}'");
        sb.AppendLine($"URL: {CurrentUrl}");
        sb.AppendLine($"TITLE: {CurrentTitle}");
        (Int32 cw, Int32 ch, Single sc) = ComputeBridgeGeometry();
        sb.AppendLine($"VIEWPORT: {_vpW}x{_vpH} (bridge={cw}x{ch}@{sc:0.00}x desktop={_desktopMode} darkWeb={_darkWebMode})");
        lock (Tabs)
        {
            sb.AppendLine($"TABS: {Tabs.Count} (active={ActiveTargetId})");
        }
        lock (_frameLock)
        {
            sb.AppendLine($"FRAME: {(_latestFrame is not null ? $"{_latestFrame.Width}x{_latestFrame.Height}" : "null")}  SEQ: {_lastFrameSeq}  FLAGS: 0x{_lastFrameFlags:X}");
        }
        if (!String.IsNullOrEmpty(_lastDiagText))
        {
            sb.AppendLine($"INNER_TEXT: {_lastDiagText}");
        }
        return sb.ToString();
    }

    // =========================================================================
    // ZERO-COPY SEQLOCK MMAP FRAMEBUFFER READER (/dev/shm/lumos-wpe.fb)
    // =========================================================================

    internal readonly record struct FbHeaderSnapshot(
        UInt32 Magic,
        Int32 Width,
        Int32 Height,
        Int32 Stride,
        UInt32 FrameSeq,
        UInt32 Flags);

    internal static Boolean TryParseHeader(ReadOnlySpan<Byte> header, out FbHeaderSnapshot snap)
    {
        if (header.Length < 24)
        {
            snap = default;
            return false;
        }

        UInt32 magic = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(0, 4));
        UInt32 w = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(4, 4));
        UInt32 h = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(8, 4));
        UInt32 stride = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(12, 4));
        UInt32 seq = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(16, 4));
        UInt32 flags = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(20, 4));
        if (magic != FbMagic || w == 0 || h == 0 || w > FbMaxDim || h > FbMaxDim || stride < w * 4U)
        {
            snap = default;
            return false;
        }

        snap = new FbHeaderSnapshot(magic, (Int32)w, (Int32)h, (Int32)stride, seq, flags);
        return true;
    }

    private async Task FrameCaptureLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            Boolean changed = false;
            try
            {
                lock (_fbLock)
                {
                    if (_fbMap == IntPtr.Zero) TryOpenFbFile();
                    if (_fbMap != IntPtr.Zero && ReadSeqlockFrame())
                    {
                        _dirty = true;
                        changed = true;
                    }
                }
            }
            catch
            {
                CloseFbHandle();
            }

            Int64 sinceTouch = Environment.TickCount64 - Volatile.Read(ref _lastInteractionMs);
            Int32 delayMs = (changed || _isLoading || sinceTouch < 1200) ? 8 : 32;
            await Task.Delay(delayMs, token).ConfigureAwait(false);
        }
    }

    private unsafe void TryOpenFbFile()
    {
        if (!File.Exists(_fbPath)) return;
        Int32 fd = NativeLinuxInterop.Open(_fbPath, NativeLinuxInterop.O_RDONLY);
        if (fd < 0) return;

        void* mapped = NativeLinuxInterop.Mmap(
            null,
            (UIntPtr)FbTotalBytes,
            NativeLinuxInterop.PROT_READ,
            NativeLinuxInterop.MAP_SHARED,
            fd,
            IntPtr.Zero);
        if (mapped == (void*)-1 || mapped == null)
        {
            NativeLinuxInterop.Close(fd);
            return;
        }

        _fbFd = fd;
        _fbMap = (IntPtr)mapped;
        _fbMapLen = (UIntPtr)FbTotalBytes;
    }

    private unsafe Boolean ReadSeqlockFrame()
    {
        Byte* map = (Byte*)_fbMap;
        if (map == null) return false;

        UInt32* seqPtr = (UInt32*)(map + 16);
        UInt32 seq1 = Volatile.Read(ref *seqPtr);
        if (seq1 == 0U || (seq1 & 1U) != 0U || seq1 == _lastFrameSeq)
        {
            return false;
        }

        Thread.MemoryBarrier();
        if (!TryParseHeader(new ReadOnlySpan<Byte>(map, FbHeaderBytes), out FbHeaderSnapshot hdr))
        {
            return false;
        }

        Int32 w = hdr.Width;
        Int32 h = hdr.Height;
        Int32 totalPx = w * h;
        Int32 slot = _frameRingWriteIdx;
        RgbaImage? dstImg = _frameRing[slot];
        if (dstImg is null || dstImg.Width != w || dstImg.Height != h || dstImg.Pixels.Length != totalPx)
        {
            dstImg = new RgbaImage(w, h, new UInt32[totalPx]);
            _frameRing[slot] = dstImg;
        }

        Byte* pixBase = map + FbHeaderBytes;
        Int64 rowBytes = (Int64)w * 4L;
        fixed (UInt32* dstBase = dstImg.Pixels)
        {
            if (hdr.Stride == rowBytes)
            {
                Buffer.MemoryCopy(pixBase, dstBase, rowBytes * h, rowBytes * h);
            }
            else
            {
                for (Int32 y = 0; y < h; y++)
                {
                    Buffer.MemoryCopy(pixBase + ((Int64)y * hdr.Stride), dstBase + (y * w), rowBytes, rowBytes);
                }
            }
        }

        Thread.MemoryBarrier();
        UInt32 seq2 = Volatile.Read(ref *seqPtr);
        if (seq1 != seq2)
        {
            // Bridge updated mid-copy — skip and pick up the crisp frame on next 8 ms tick!
            return false;
        }

        _frameRingWriteIdx = (slot + 1) % _frameRing.Length;
        _lastFrameSeq = seq2;
        _lastFrameFlags = hdr.Flags;
        lock (_frameLock)
        {
            _latestFrame = dstImg;
        }

        return true;
    }

    private void CloseSocketHandles()
    {
        lock (_sendLock)
        {
            try { _writer?.Dispose(); } catch { }
            try { _stream?.Dispose(); } catch { }
            try { _sock?.Dispose(); } catch { }
            _writer = null;
            _stream = null;
            _sock = null;
        }
    }

    private unsafe void CloseFbHandle()
    {
        lock (_fbLock)
        {
            if (_fbMap != IntPtr.Zero)
            {
                try { _ = NativeLinuxInterop.Munmap((void*)_fbMap, _fbMapLen); } catch { }
                _fbMap = IntPtr.Zero;
                _fbMapLen = UIntPtr.Zero;
            }

            if (_fbFd >= 0)
            {
                try { _ = NativeLinuxInterop.Close(_fbFd); } catch { }
                _fbFd = -1;
            }

            _lastFrameSeq = 0;
        }
    }

    public void StopDaemon()
    {
        try
        {
            SendLine("QUIT");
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
        CloseSocketHandles();
        CloseFbHandle();
        try { _cts.Dispose(); } catch { }
    }
}
