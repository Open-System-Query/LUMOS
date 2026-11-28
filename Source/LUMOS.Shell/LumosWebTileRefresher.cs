using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace LUMOS.Shell;

/// <summary>
/// Lightweight, non-blocking background renderer for non-interactable live web monitor tiles
/// (Browser tile and pinned site tiles). Reuses Chromium CDP on 127.0.0.1:9222 via a short-lived
/// temporary tab so user browsing tabs are preserved, and automatically shuts down temporary
/// Chromium instances on low-RAM (&lt;= 800 MB, e.g. Lumia 520) devices right after capturing.
/// </summary>
internal sealed class LumosWebTileRefresher : IDisposable
{
    private static readonly HttpClient LocalHttp = new() { Timeout = TimeSpan.FromSeconds(5) };

    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _captureGate = new(1, 1);
    private readonly Dictionary<String, Int64> _lastRunMs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<String, String> _lastStatus = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<String> _refreshing = new(StringComparer.OrdinalIgnoreCase);
    private readonly Object _stateLock = new();

    private Int64 _lastPollMs;
    private volatile Boolean _dirty;
    private Boolean _disposed;

    public Boolean ConsumeDirty()
    {
        if (!_dirty) return false;
        _dirty = false;
        return true;
    }

    public Boolean IsRefreshing(String appId)
    {
        lock (_stateLock)
        {
            return _refreshing.Contains(appId);
        }
    }

    public String GetStatusLabel(String appId)
    {
        lock (_stateLock)
        {
            if (_refreshing.Contains(appId)) return "Updating...";
            if (_lastStatus.TryGetValue(appId, out String? st) && !String.IsNullOrEmpty(st)) return st;
        }

        try
        {
            String meta = LumosTilePrefsStore.GetWebTileMetaPath(appId);
            if (File.Exists(meta))
            {
                String[] parts = File.ReadAllText(meta, Encoding.UTF8).Trim().Split('|');
                if (parts.Length >= 3 && !String.IsNullOrWhiteSpace(parts[2]))
                {
                    return parts[2].Trim();
                }
            }
        }
        catch { }

        return String.Empty;
    }

    public void Tick(Int64 nowMs, LumosStartLayoutStore layoutStore, Boolean isLowRamDevice)
    {
        if (_disposed || !OperatingSystem.IsLinux()) return;
        if (nowMs - _lastPollMs < 5000) return;
        _lastPollMs = nowMs;

        List<StartTilePrefs> monitors = LumosTilePrefsStore.GetWebMonitorTiles();
        if (monitors.Count == 0) return;

        for (Int32 i = 0; i < monitors.Count; i++)
        {
            StartTilePrefs m = monitors[i];
            if (String.IsNullOrWhiteSpace(m.WebUrl)) continue;
            if (!layoutStore.IsPinned(m.AppId)) continue;

            Boolean hasImage = File.Exists(LumosTilePrefsStore.GetWebTileImagePath(m.AppId));
            Int64 lastMs;
            Boolean busy;
            lock (_stateLock)
            {
                _lastRunMs.TryGetValue(m.AppId, out lastMs);
                busy = _refreshing.Contains(m.AppId);
            }

            if (busy) continue;

            // Refresh immediately once if image is missing, or periodically when WebRefreshSeconds > 0
            Boolean dueInitial = !hasImage && lastMs == 0;
            Boolean duePeriodic = m.WebRefreshSeconds > 0 && (lastMs == 0 || (nowMs - lastMs) >= (m.WebRefreshSeconds * 1000L));
            if (dueInitial || duePeriodic)
            {
                EnqueueRefresh(m.AppId, m.WebUrl, isLowRamDevice);
            }
        }
    }

    public void RequestImmediateRefresh(String appId, String url, Boolean isLowRamDevice)
    {
        if (_disposed || !OperatingSystem.IsLinux() || String.IsNullOrWhiteSpace(url)) return;
        EnqueueRefresh(appId, url, isLowRamDevice);
    }

    private void EnqueueRefresh(String appId, String rawUrl, Boolean isLowRamDevice)
    {
        String normId = appId.Trim().ToLowerInvariant();
        String url = LumosUrlHelper.NormalizeUserInputToUrl(rawUrl);
        lock (_stateLock)
        {
            if (!_refreshing.Add(normId)) return;
            _lastRunMs[normId] = Environment.TickCount64;
        }

        _dirty = true;
        _ = Task.Run(() => CaptureTileAsync(normId, url, isLowRamDevice, _cts.Token), _cts.Token);
    }

    private async Task CaptureTileAsync(String appId, String url, Boolean isLowRamDevice, CancellationToken token)
    {
        await _captureGate.WaitAsync(token).ConfigureAwait(false);
        Boolean startedChromium = false;
        String? tempTabId = null;
        String? prevActiveId = null;
        try
        {
            if (!LumosChromiumEngine.IsRuntimeInstalled())
            {
                SetStatus(appId, "Unavailable");
                return;
            }

            Int32 port = LumosChromiumEngine.DefaultPort;
            Boolean alive = await CheckDevToolsAliveAsync(port, token).ConfigureAwait(false);
            if (!alive)
            {
                startedChromium = true;
                if (!await StartChromiumForSnapshotAsync(port, token).ConfigureAwait(false))
                {
                    SetStatus(appId, "Offline");
                    return;
                }
            }

            // Record user's currently active tab so we restore it immediately after capture
            prevActiveId = await GetFirstPageTargetIdAsync(port, token).ConfigureAwait(false);

            (String? newId, String? wsUrl) = await CreateTempTabAsync(port, token).ConfigureAwait(false);
            if (String.IsNullOrEmpty(newId) || String.IsNullOrEmpty(wsUrl))
            {
                SetStatus(appId, "Retry soon");
                return;
            }

            tempTabId = newId;
            // Activate temporary tab while Start is in foreground so Chromium paints its compositor surface immediately
            try
            {
                using HttpResponseMessage _ = await LocalHttp.GetAsync($"http://127.0.0.1:{port}/json/activate/{tempTabId}", token).ConfigureAwait(false);
            }
            catch { }

            (Byte[]? pngBytes, String title) = await CaptureViaCdpAsync(wsUrl, url, token).ConfigureAwait(false);
            if (pngBytes is not null && pngBytes.Length > 200)
            {
                Directory.CreateDirectory("/data/lumos");
                String dstPng = LumosTilePrefsStore.GetWebTileImagePath(appId);
                String tmpPng = dstPng + ".tmp";
                await File.WriteAllBytesAsync(tmpPng, pngBytes, token).ConfigureAwait(false);
                File.Move(tmpPng, dstPng, overwrite: true);

                String cleanTitle = String.IsNullOrWhiteSpace(title)
                    ? LumosUrlHelper.FormatDisplayAddress(url, "Web")
                    : title.Replace('|', ' ').Replace('\n', ' ').Replace('\r', ' ').Trim();
                String stamp = LumosClockSettings.FormatTime(LumosClockSettings.GetLocalNow());
                String metaPath = LumosTilePrefsStore.GetWebTileMetaPath(appId);
                await File.WriteAllTextAsync(metaPath, $"{cleanTitle}|{url}|{stamp}\n", Encoding.UTF8, token).ConfigureAwait(false);
                SetStatus(appId, stamp);
            }
            else
            {
                SetStatus(appId, "No signal");
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            SetStatus(appId, "Retry soon");
        }
        finally
        {
            try
            {
                Int32 port = LumosChromiumEngine.DefaultPort;
                if (!String.IsNullOrEmpty(prevActiveId))
                {
                    using HttpResponseMessage _ = await LocalHttp.GetAsync($"http://127.0.0.1:{port}/json/activate/{prevActiveId}", CancellationToken.None).ConfigureAwait(false);
                }

                if (!String.IsNullOrEmpty(tempTabId))
                {
                    using HttpResponseMessage _ = await LocalHttp.GetAsync($"http://127.0.0.1:{port}/json/close/{tempTabId}", CancellationToken.None).ConfigureAwait(false);
                }

                // On low-RAM phones (e.g. Lumia 520 512 MB), release Chromium immediately if we spawned it just for this tile refresh
                if (startedChromium && isLowRamDevice && File.Exists(LumosChromiumEngine.StopperPath))
                {
                    ProcessStartInfo stopPsi = new("/bin/sh", LumosChromiumEngine.StopperPath) { UseShellExecute = false };
                    using Process? sp = Process.Start(stopPsi);
                    sp?.WaitForExit(1500);
                }
            }
            catch { }

            lock (_stateLock)
            {
                _refreshing.Remove(appId);
                _lastRunMs[appId] = Environment.TickCount64;
            }

            _dirty = true;
            _captureGate.Release();
        }
    }

    private void SetStatus(String appId, String status)
    {
        lock (_stateLock)
        {
            _lastStatus[appId] = status;
        }
    }

    private static async Task<Boolean> CheckDevToolsAliveAsync(Int32 port, CancellationToken token)
    {
        try
        {
            using HttpResponseMessage resp = await LocalHttp.GetAsync($"http://127.0.0.1:{port}/json/version", token).ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<Boolean> StartChromiumForSnapshotAsync(Int32 port, CancellationToken token)
    {
        try
        {
            ProcessStartInfo psi = new()
            {
                FileName = "/bin/sh",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add(LumosChromiumEngine.LauncherPath);
            psi.ArgumentList.Add(port.ToString(CultureInfo.InvariantCulture));
            psi.ArgumentList.Add("about:blank");
            psi.ArgumentList.Add("960");
            psi.ArgumentList.Add("960");
            psi.ArgumentList.Add("2.025");

            using Process? proc = Process.Start(psi);
            if (proc is not null)
            {
                await proc.WaitForExitAsync(token).ConfigureAwait(false);
            }

            for (Int32 i = 0; i < 60 && !token.IsCancellationRequested; i++)
            {
                if (await CheckDevToolsAliveAsync(port, token).ConfigureAwait(false))
                {
                    return true;
                }

                await Task.Delay(250, token).ConfigureAwait(false);
            }
        }
        catch { }

        return false;
    }

    private static async Task<String?> GetFirstPageTargetIdAsync(Int32 port, CancellationToken token)
    {
        try
        {
            String json = await LocalHttp.GetStringAsync($"http://127.0.0.1:{port}/json/list", token).ConfigureAwait(false);
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
            foreach (JsonElement item in doc.RootElement.EnumerateArray())
            {
                String type = item.TryGetProperty("type", out JsonElement tp) ? (tp.GetString() ?? String.Empty) : String.Empty;
                if (!type.Equals("page", StringComparison.OrdinalIgnoreCase)) continue;
                String id = item.TryGetProperty("id", out JsonElement idE) ? (idE.GetString() ?? String.Empty) : String.Empty;
                if (!String.IsNullOrEmpty(id)) return id;
            }
        }
        catch { }

        return null;
    }

    private static async Task<(String? Id, String? WsUrl)> CreateTempTabAsync(Int32 port, CancellationToken token)
    {
        String endpoint = $"http://127.0.0.1:{port}/json/new?about:blank";
        for (Int32 attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                using HttpRequestMessage req = new(attempt == 0 ? HttpMethod.Put : HttpMethod.Get, endpoint);
                using HttpResponseMessage resp = await LocalHttp.SendAsync(req, token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) continue;
                String json = await resp.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                using JsonDocument doc = JsonDocument.Parse(json);
                String id = doc.RootElement.TryGetProperty("id", out JsonElement idE) ? (idE.GetString() ?? String.Empty) : String.Empty;
                String ws = doc.RootElement.TryGetProperty("webSocketDebuggerUrl", out JsonElement wsE) ? (wsE.GetString() ?? String.Empty) : String.Empty;
                if (!String.IsNullOrEmpty(id) && !String.IsNullOrEmpty(ws))
                {
                    return (id, ws);
                }
            }
            catch { }
        }

        return (null, null);
    }

    private static async Task<(Byte[]? Png, String Title)> CaptureViaCdpAsync(String wsUrl, String url, CancellationToken token)
    {
        using ClientWebSocket ws = new();
        using CancellationTokenSource capCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        capCts.CancelAfter(TimeSpan.FromSeconds(24));
        CancellationToken ct = capCts.Token;

        await ws.ConnectAsync(new Uri(wsUrl), ct).ConfigureAwait(false);
        Int32 nextId = 1;

        async Task<Int32> SendAsync(String method, Action<Utf8JsonWriter>? writeParams)
        {
            Int32 id = nextId++;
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

            await ws.SendAsync(new ArraySegment<Byte>(ms.ToArray()), WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
            return id;
        }

        async Task<String?> RecvMessageAsync(TimeSpan timeout)
        {
            using CancellationTokenSource rCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            rCts.CancelAfter(timeout);
            Byte[] buf = new Byte[32768];
            using MemoryStream ms = new();
            try
            {
                WebSocketReceiveResult res;
                do
                {
                    res = await ws.ReceiveAsync(new ArraySegment<Byte>(buf), rCts.Token).ConfigureAwait(false);
                    if (res.MessageType == WebSocketMessageType.Close) return null;
                    ms.Write(buf, 0, res.Count);
                }
                while (!res.EndOfMessage && ms.Length < 12 * 1024 * 1024);

                return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (Int32)ms.Length);
            }
            catch
            {
                return null;
            }
        }

        async Task<String?> WaitReplyAsync(Int32 targetId, TimeSpan timeout)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.Elapsed < timeout && !ct.IsCancellationRequested)
            {
                TimeSpan rem = timeout - sw.Elapsed;
                if (rem <= TimeSpan.Zero) break;
                String? msg = await RecvMessageAsync(rem).ConfigureAwait(false);
                if (msg is null) break;
                try
                {
                    using JsonDocument d = JsonDocument.Parse(msg);
                    if (d.RootElement.TryGetProperty("id", out JsonElement idE) &&
                        idE.TryGetInt32(out Int32 gotId) && gotId == targetId)
                    {
                        return d.RootElement.TryGetProperty("result", out JsonElement rE) ? rE.GetRawText() : String.Empty;
                    }
                }
                catch { }
            }

            return null;
        }

        Int32 idPage = await SendAsync("Page.enable", null).ConfigureAwait(false);
        _ = await WaitReplyAsync(idPage, TimeSpan.FromSeconds(2)).ConfigureAwait(false);

        if (DateTime.UtcNow.Year < 2024)
        {
            Int32 idSec = await SendAsync("Security.setIgnoreCertificateErrors", w => w.WriteBoolean("ignore", true)).ConfigureAwait(false);
            _ = await WaitReplyAsync(idSec, TimeSpan.FromSeconds(1)).ConfigureAwait(false);
        }

        Int32 idUa = await SendAsync("Emulation.setUserAgentOverride", w =>
            w.WriteString("userAgent", "Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Mobile Safari/537.36")).ConfigureAwait(false);
        _ = await WaitReplyAsync(idUa, TimeSpan.FromSeconds(2)).ConfigureAwait(false);

        Int32 idMet = await SendAsync("Emulation.setDeviceMetricsOverride", w =>
        {
            w.WriteNumber("width", 400);
            w.WriteNumber("height", 440);
            w.WriteNumber("deviceScaleFactor", 2.0);
            w.WriteBoolean("mobile", true);
            w.WriteNumber("screenWidth", 400);
            w.WriteNumber("screenHeight", 440);
        }).ConfigureAwait(false);
        _ = await WaitReplyAsync(idMet, TimeSpan.FromSeconds(2)).ConfigureAwait(false);

        _ = await SendAsync("Page.navigate", w => w.WriteString("url", url)).ConfigureAwait(false);

        // Wait for DOM ready or full load (up to 8.5s) then let images/CSS settle cleanly
        Stopwatch loadSw = Stopwatch.StartNew();
        Boolean domReady = false;
        Boolean fullLoaded = false;
        while (loadSw.Elapsed < TimeSpan.FromSeconds(8.5) && !ct.IsCancellationRequested)
        {
            String? msg = await RecvMessageAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false);
            if (msg is null) continue;
            if (msg.Contains("\"Page.domContentEventFired\"", StringComparison.Ordinal))
            {
                domReady = true;
            }

            if (msg.Contains("\"Page.loadEventFired\"", StringComparison.Ordinal) ||
                msg.Contains("\"Page.frameStoppedLoading\"", StringComparison.Ordinal))
            {
                fullLoaded = true;
                break;
            }

            if (domReady && loadSw.Elapsed >= TimeSpan.FromSeconds(3.0))
            {
                break;
            }
        }

        // Brief paint/JS settle delay so dashboards, charts, and web fonts finish painting
        await Task.Delay(fullLoaded ? 650 : 1100, ct).ConfigureAwait(false);

        String title = String.Empty;
        Int32 idTitle = await SendAsync("Runtime.evaluate", w =>
        {
            w.WriteString("expression", "document.title || ''");
            w.WriteBoolean("returnByValue", true);
        }).ConfigureAwait(false);
        String? titleJson = await WaitReplyAsync(idTitle, TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        if (!String.IsNullOrEmpty(titleJson))
        {
            try
            {
                using JsonDocument td = JsonDocument.Parse(titleJson);
                if (td.RootElement.TryGetProperty("result", out JsonElement rE) &&
                    rE.TryGetProperty("value", out JsonElement vE))
                {
                    title = vE.GetString() ?? String.Empty;
                }
            }
            catch { }
        }

        Int32 idCap = await SendAsync("Page.captureScreenshot", w =>
        {
            w.WriteString("format", "png");
            w.WriteBoolean("fromSurface", true);
        }).ConfigureAwait(false);
        String? capJson = await WaitReplyAsync(idCap, TimeSpan.FromSeconds(6)).ConfigureAwait(false);
        if (!String.IsNullOrEmpty(capJson))
        {
            try
            {
                using JsonDocument cd = JsonDocument.Parse(capJson);
                if (cd.RootElement.TryGetProperty("data", out JsonElement dataE))
                {
                    String? b64 = dataE.GetString();
                    if (!String.IsNullOrEmpty(b64))
                    {
                        return (Convert.FromBase64String(b64), title);
                    }
                }
            }
            catch { }
        }

        return (null, title);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _cts.Cancel(); } catch { }
        try { _cts.Dispose(); } catch { }
        try { _captureGate.Dispose(); } catch { }
    }
}
