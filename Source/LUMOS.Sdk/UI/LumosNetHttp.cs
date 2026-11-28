using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;

namespace LUMOS.Sdk;

/// <summary>
/// Shared NativeAOT-safe HTTPS handler factory for LUMOS OS apps (Maps, Weather, Browser, Today feed).
/// Ensures OpenSSL locates the bundled root CA store (/etc/ssl/certs/ca-certificates.crt) and,
/// only while the device's pre-NTP boot clock is still in 1970 (Year &lt; 2025), tolerates strictly
/// <see cref="X509ChainStatusFlags.NotTimeValid"/> while still enforcing full cryptographic CA validation.
/// </summary>
public static class LumosNetHttp
{
    private static readonly String[] CertBundleCandidates =
    [
        "/etc/ssl/certs/ca-certificates.crt",
        "/etc/ssl/cert.pem",
        "/etc/ssl/certs/ca-bundle.crt"
    ];

    public static void EnsureSslCertEnv()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        if (String.IsNullOrEmpty(Environment.GetEnvironmentVariable("SSL_CERT_DIR")) && Directory.Exists("/etc/ssl/certs"))
        {
            Environment.SetEnvironmentVariable("SSL_CERT_DIR", "/etc/ssl/certs");
        }

        if (!String.IsNullOrEmpty(Environment.GetEnvironmentVariable("SSL_CERT_FILE")))
        {
            return;
        }

        for (Int32 i = 0; i < CertBundleCandidates.Length; i++)
        {
            if (File.Exists(CertBundleCandidates[i]))
            {
                Environment.SetEnvironmentVariable("SSL_CERT_FILE", CertBundleCandidates[i]);
                return;
            }
        }
    }

    public static SocketsHttpHandler CreateHandler(
        TimeSpan connectTimeout,
        Boolean allowAutoRedirect = true,
        Int32 maxRedirects = 8,
        Boolean enableBrotli = false,
        CookieContainer? cookieContainer = null,
        Func<String, Boolean>? allowInsecureHost = null)
    {
        EnsureSslCertEnv();

        DecompressionMethods decomp = DecompressionMethods.GZip | DecompressionMethods.Deflate;
        if (enableBrotli)
        {
            decomp |= DecompressionMethods.Brotli;
        }

        SocketsHttpHandler handler = new()
        {
            AutomaticDecompression = decomp,
            AllowAutoRedirect = allowAutoRedirect,
            MaxAutomaticRedirections = maxRedirects,
            ConnectTimeout = connectTimeout,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            UseCookies = cookieContainer is not null,
            SslOptions = new SslClientAuthenticationOptions
            {
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                RemoteCertificateValidationCallback = (sender, cert, chain, errors) =>
                    ValidateServerCertificate(sender, cert, chain, errors, allowInsecureHost)
            }
        };

        if (cookieContainer is not null)
        {
            handler.CookieContainer = cookieContainer;
        }

        return handler;
    }

    private static Boolean ValidateServerCertificate(
        Object sender,
        X509Certificate? certificate,
        X509Chain? chain,
        SslPolicyErrors sslPolicyErrors,
        Func<String, Boolean>? allowInsecureHost)
    {
        if (sslPolicyErrors == SslPolicyErrors.None)
        {
            return true;
        }

        // Check explicit per-host session exception granted by the user in Browser
        if (allowInsecureHost is not null && sender is SslStream sslStream && !String.IsNullOrEmpty(sslStream.TargetHostName))
        {
            if (allowInsecureHost(sslStream.TargetHostName))
            {
                return true;
            }
        }

        // Tolerate strictly non-fatal revocation-unavailable errors (OCSP/CRL unreachable on mobile/offline)
        // and, ONLY while the cold PM8xxx boot RTC is still in 1970 (Year < 2025), tolerate NotTimeValid
        // while keeping full cryptographic CA validation intact and triggering background SNTP sync.
        if (sslPolicyErrors == SslPolicyErrors.RemoteCertificateChainErrors && chain is not null)
        {
            Boolean clockPreNtp = DateTime.UtcNow.Year < 2025;
            Boolean sawTimeIssue = false;
            Boolean allTolerable = true;
            X509ChainStatus[] statuses = chain.ChainStatus;
            for (Int32 i = 0; i < statuses.Length; i++)
            {
                X509ChainStatusFlags st = statuses[i].Status;
                if (st is X509ChainStatusFlags.NoError
                    or X509ChainStatusFlags.RevocationStatusUnknown
                    or X509ChainStatusFlags.OfflineRevocation)
                {
                    continue;
                }

                if (clockPreNtp && st is X509ChainStatusFlags.NotTimeValid or X509ChainStatusFlags.NotTimeNested)
                {
                    sawTimeIssue = true;
                    continue;
                }

                allTolerable = false;
                break;
            }

            if (allTolerable)
            {
                if (sawTimeIssue)
                {
                    LumosTimeSync.TriggerBackgroundSync();
                }

                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// Pure .NET 11 NativeAOT SNTP (RFC 4330 UDP/123) + HTTP Date header fallback wall-clock synchronizer.
/// Automatically corrects the RM-940's 1970 RTC boot epoch as soon as Wi-Fi connectivity is available.
/// </summary>
public static class LumosTimeSync
{
    private const String SyncedMarkerPath = "/run/lumos-time-synced";

    private static readonly String[] NtpHosts =
    [
        "time.cloudflare.com",
        "pool.ntp.org",
        "time.google.com"
    ];

    private static readonly String[] HttpDateUrls =
    [
        "http://connectivitycheck.gstatic.com/generate_204",
        "http://captive.apple.com/"
    ];

    private static volatile Boolean _inFlight;
    private static Int64 _lastAttemptMs = -60_000;

    public static void TriggerBackgroundSync(Boolean force = false)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        if (!force && DateTime.UtcNow.Year >= 2025)
        {
            return;
        }

        Int64 nowMs = Environment.TickCount64;
        if (_inFlight || (!force && nowMs - _lastAttemptMs < 25_000))
        {
            return;
        }

        _inFlight = true;
        _lastAttemptMs = nowMs;

        _ = Task.Run(async () =>
        {
            try
            {
                DateTime? utc = await TryQuerySntpAsync().ConfigureAwait(false);
                if (utc is null)
                {
                    utc = await TryQueryHttpDateAsync().ConfigureAwait(false);
                }

                if (utc is DateTime validUtc && validUtc.Year >= 2025 && validUtc.Year <= 2040)
                {
                    ApplySystemUtcClock(validUtc);
                }
            }
            catch
            {
                // Offline or unreachable — retry cleanly on next network event.
            }
            finally
            {
                _inFlight = false;
            }
        });
    }

    private static async Task<DateTime?> TryQuerySntpAsync()
    {
        for (Int32 i = 0; i < NtpHosts.Length; i++)
        {
            try
            {
                IPAddress[] addrs = await Dns.GetHostAddressesAsync(NtpHosts[i]).ConfigureAwait(false);
                IPAddress? v4 = null;
                for (Int32 a = 0; a < addrs.Length; a++)
                {
                    if (addrs[a].AddressFamily == AddressFamily.InterNetwork)
                    {
                        v4 = addrs[a];
                        break;
                    }
                }

                if (v4 is null)
                {
                    continue;
                }

                using UdpClient udp = new(AddressFamily.InterNetwork);
                udp.Connect(v4, 123);

                Byte[] req = new Byte[48];
                req[0] = 0x1B; // LI=0, VN=3, Mode=3 (Client)
                await udp.SendAsync(req, req.Length).ConfigureAwait(false);

                using CancellationTokenSource cts = new(TimeSpan.FromSeconds(3));
                UdpReceiveResult resp = await udp.ReceiveAsync(cts.Token).ConfigureAwait(false);
                if (resp.Buffer.Length >= 48)
                {
                    UInt32 secsSince1900 = BinaryPrimitives.ReadUInt32BigEndian(resp.Buffer.AsSpan(40, 4));
                    if (secsSince1900 > 2_208_988_800U)
                    {
                        Int64 unixSecs = (Int64)secsSince1900 - 2_208_988_800L;
                        DateTime utc = DateTimeOffset.FromUnixTimeSeconds(unixSecs).UtcDateTime;
                        if (utc.Year >= 2025 && utc.Year <= 2040)
                        {
                            return utc;
                        }
                    }
                }
            }
            catch
            {
                // Try next NTP host.
            }
        }

        return null;
    }

    private static async Task<DateTime?> TryQueryHttpDateAsync()
    {
        using SocketsHttpHandler h = new()
        {
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(4)
        };
        using HttpClient hc = new(h) { Timeout = TimeSpan.FromSeconds(5) };

        for (Int32 i = 0; i < HttpDateUrls.Length; i++)
        {
            try
            {
                using HttpRequestMessage req = new(HttpMethod.Head, HttpDateUrls[i]);
                using HttpResponseMessage resp = await hc.SendAsync(req).ConfigureAwait(false);
                if (resp.Headers.Date is DateTimeOffset dto)
                {
                    DateTime utc = dto.UtcDateTime;
                    if (utc.Year >= 2025 && utc.Year <= 2040)
                    {
                        return utc;
                    }
                }
            }
            catch
            {
                // Try next fallback URL.
            }
        }

        return null;
    }

    private static void ApplySystemUtcClock(DateTime utc)
    {
        String iso = utc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        if (!RunDateCommand($"-u -s \"{iso}\""))
        {
            String busyboxFmt = utc.ToString("MMddHHmmyyyy.ss", CultureInfo.InvariantCulture);
            RunDateCommand($"-u {busyboxFmt}");
        }

        if (DateTime.UtcNow.Year >= 2025)
        {
            try
            {
                File.WriteAllText(SyncedMarkerPath, $"{iso} UTC\n");
            }
            catch { }

            LumosCalendarFeed.TriggerBackgroundRefresh(force: true);
        }
    }

    private static Boolean RunDateCommand(String args)
    {
        try
        {
            ProcessStartInfo psi = new()
            {
                FileName = File.Exists("/bin/date") ? "/bin/date" : "date",
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using Process? proc = Process.Start(psi);
            if (proc is null)
            {
                return false;
            }

            proc.WaitForExit(3000);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}

public static class LumosUrlHelper
{
    public const String DefaultHomeUrl = "https://www.google.nl";

    public static String NormalizeUserInputToUrl(String input)
    {
        String s = input.Trim();
        if (String.IsNullOrEmpty(s)) return DefaultHomeUrl;
        if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            s.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            s.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            return s;
        if (!s.Contains(' ') && s.Contains('.') && !s.StartsWith('.') && !s.EndsWith('.'))
            return "https://" + s;
        return $"https://www.google.nl/search?q={Uri.EscapeDataString(s)}";
    }

    public static String FormatDisplayAddress(String url, String fallbackTitle)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out Uri? u) && !String.IsNullOrEmpty(u.Host))
        {
            String host = u.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.Host[4..] : u.Host;
            String path = u.AbsolutePath.TrimEnd('/');
            return String.IsNullOrEmpty(path) ? host : host + path;
        }
        return String.IsNullOrEmpty(fallbackTitle) ? url : fallbackTitle;
    }
}
