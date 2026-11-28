using System.Globalization;
using System.Text;

namespace LUMOS.Shell;

/// <summary>
/// 100% Pure .NET 11 Non-Blocking Wi-Fi Manager for LUMOS OS on Qualcomm WCNSS (wlan0).
/// Coordinates atomically with wpo-init's proven kernel WEXT ioctl scanner, /usr/bin/wpa_supplicant
/// (-D nl80211,wext), and pure-C RFC 2131 DHCPv4 stack via /run/wpo-req, parses live state from
/// /run/wpo-wifi.txt &amp; /run/wpo-wifi-conn.txt, persists credentials for auto-reconnect, and mirrors
/// obtained DNS servers directly into the /wpo chroot's /etc/resolv.conf for Browser &amp; Store.
/// </summary>
internal static class LumosWifiManager
{
    private const String ReqPath = "/run/wpo-req";
    private const String ReqTmpPath = "/run/wpo-req.tmp";
    private const String WifiStatePath = "/run/wpo-wifi.txt";
    private const String WifiConnPath = "/run/wpo-wifi-conn.txt";
    private const String SavedWifiPath = "/data/lumos/wifi-saved.cfg";
    private const String ResolvConfPath = "/etc/resolv.conf";

    private static String _lastSyncedDns = String.Empty;

    public static Boolean HasWifiInterface()
    {
        try
        {
            return Directory.Exists("/sys/class/net/wlan0") ||
                   Directory.Exists("/sys/class/net/wlan0/wireless");
        }
        catch
        {
            return false;
        }
    }

    public static void SetPower(Boolean on)
    {
        if (!on)
        {
            SendDaemonRequest("wifi disconnect");
            NativeLinuxInterop.Usleep(80000);
        }

        SendDaemonRequest(on ? "wifi on" : "wifi off");
    }

    public static void RequestScan()
    {
        try
        {
            // Immediately show responsive scanning status while wpo-init runs WEXT scan (~1.5-2.5s)
            String existing = File.Exists(WifiStatePath) ? File.ReadAllText(WifiStatePath, Encoding.UTF8) : String.Empty;
            if (!existing.StartsWith("STATE=SCANNING", StringComparison.Ordinal))
            {
                File.WriteAllText(WifiStatePath, "STATE=SCANNING\nIFACE=wlan0\nScanning nearby networks...\n");
            }
        }
        catch { }

        SendDaemonRequest("wifi scan");
    }

    public static void RequestConnect(String ssid, String password, Boolean saveCredentials = true)
    {
        String cleanSsid = ssid.Replace('|', ' ').Replace('\n', ' ').Replace('\r', ' ').Trim();
        String cleanPass = password.Replace('|', ' ').Replace('\n', ' ').Replace('\r', ' ');
        if (String.IsNullOrEmpty(cleanSsid)) return;

        if (saveCredentials)
        {
            SaveCredentials(cleanSsid, cleanPass);
        }

        try
        {
            File.WriteAllText(WifiConnPath, $"CONN=ASSOCIATING\nSSID={cleanSsid}\nAuthenticating...\n");
        }
        catch { }

        SendDaemonRequest($"wifi_conn|{cleanSsid}|{cleanPass}");
    }

    public static void RequestDisconnect()
    {
        SendDaemonRequest("wifi disconnect");
    }

    public static void ForgetSavedNetwork()
    {
        RequestDisconnect();
        try
        {
            if (File.Exists(SavedWifiPath)) File.Delete(SavedWifiPath);
            if (File.Exists("/data/wpo-wifi.conf")) File.Delete("/data/wpo-wifi.conf");
        }
        catch { }
    }

    public static Boolean TryAutoReconnectSaved()
    {
        if (!OperatingSystem.IsLinux() || !HasWifiInterface()) return false;
        WifiLiveSnapshot snap = ReadSnapshot();
        if (snap.IsConnected || snap.IsConnecting) return true;

        (String ssid, String psk) = LoadSavedCredentials();
        if (String.IsNullOrEmpty(ssid)) return false;

        RequestConnect(ssid, psk, saveCredentials: false);
        return true;
    }

    public static (String Ssid, String Psk) LoadSavedCredentials()
    {
        try
        {
            if (!File.Exists(SavedWifiPath)) return (String.Empty, String.Empty);
            String ssid = String.Empty;
            String psk = String.Empty;
            String[] lines = File.ReadAllLines(SavedWifiPath, Encoding.UTF8);
            for (Int32 i = 0; i < lines.Length; i++)
            {
                if (lines[i].StartsWith("ssid=", StringComparison.Ordinal)) ssid = lines[i][5..].Trim();
                else if (lines[i].StartsWith("psk=", StringComparison.Ordinal)) psk = lines[i][4..];
            }

            return (ssid, psk);
        }
        catch
        {
            return (String.Empty, String.Empty);
        }
    }

    private static void SaveCredentials(String ssid, String psk)
    {
        try
        {
            Directory.CreateDirectory("/data/lumos");
            File.WriteAllText(SavedWifiPath, $"ssid={ssid}\npsk={psk}\n");
        }
        catch { }
    }

    public static WifiLiveSnapshot ReadSnapshot()
    {
        Boolean ifacePresent = HasWifiInterface();
        Boolean radioOn = false;
        Boolean isScanning = false;
        String detail = String.Empty;
        Dictionary<String, WifiAccessPoint> apMap = new(StringComparer.Ordinal);

        try
        {
            if (File.Exists(WifiStatePath))
            {
                String[] lines = File.ReadAllLines(WifiStatePath, Encoding.UTF8);
                for (Int32 i = 0; i < lines.Length; i++)
                {
                    String line = lines[i].Trim();
                    if (line.Length == 0) continue;
                    if (line.StartsWith("STATE=", StringComparison.Ordinal))
                    {
                        String st = line[6..].Trim().ToUpperInvariant();
                        isScanning = st == "SCANNING";
                        radioOn = st is "ON" or "SCANNING";
                    }
                    else if (line.StartsWith("AP|", StringComparison.Ordinal))
                    {
                        // Format from wpo_init.c: AP|<ssid>|<dbm> dBm|<mhz> MHz|WPA|OPEN
                        String[] parts = line.Split('|');
                        if (parts.Length >= 5)
                        {
                            String ssid = parts[1].Trim();
                            if (String.IsNullOrEmpty(ssid) || ssid == "<hidden>") continue;
                            Int32 dbm = ParseLeadingInt(parts[2], -75);
                            Int32 mhz = ParseLeadingInt(parts[3], 2412);
                            Boolean sec = !parts[4].Trim().Equals("OPEN", StringComparison.OrdinalIgnoreCase);

                            if (!apMap.TryGetValue(ssid, out WifiAccessPoint? existing) || dbm > existing.SignalDbm)
                            {
                                apMap[ssid] = new WifiAccessPoint(ssid, dbm, mhz, sec);
                            }
                        }
                    }
                    else if (!line.StartsWith("IFACE=", StringComparison.Ordinal) &&
                             !line.StartsWith("COUNT=", StringComparison.Ordinal))
                    {
                        detail = line;
                    }
                }
            }
        }
        catch { }

        // Parse connection status file
        Boolean isConnecting = false;
        Boolean isConnected = false;
        String connSsid = String.Empty;
        String ip = String.Empty;
        String gw = String.Empty;
        String dns = String.Empty;
        String ping = String.Empty;
        String connState = "DISCONNECTED";

        try
        {
            if (File.Exists(WifiConnPath))
            {
                String[] lines = File.ReadAllLines(WifiConnPath, Encoding.UTF8);
                for (Int32 i = 0; i < lines.Length; i++)
                {
                    String line = lines[i].Trim();
                    if (line.StartsWith("CONN=", StringComparison.Ordinal)) connState = line[5..].Trim().ToUpperInvariant();
                    else if (line.StartsWith("SSID=", StringComparison.Ordinal)) connSsid = line[5..].Trim();
                    else if (line.StartsWith("IP=", StringComparison.Ordinal)) ip = line[3..].Trim();
                    else if (line.StartsWith("GW=", StringComparison.Ordinal)) gw = line[3..].Trim();
                    else if (line.StartsWith("DNS=", StringComparison.Ordinal)) dns = line[4..].Trim();
                    else if (line.StartsWith("PING=", StringComparison.Ordinal)) ping = line[5..].Trim();
                    else if (line.Length > 0 && connState is "FAILED" or "NO_DHCP" or "ERR") detail = line;
                }
            }
        }
        catch { }

        isConnecting = connState is "ASSOCIATING" or "DHCP";
        isConnected = connState == "CONNECTED" && !String.IsNullOrEmpty(ip);
        if (isConnected || isConnecting) radioOn = true;

        // CRITICAL: wpo-init writes /etc/resolv.conf in the initramfs root, NOT inside /wpo chroot!
        // Mirror DNS into /wpo's /etc/resolv.conf immediately so .NET HttpClient (Browser/Store) resolves domains!
        if (isConnected)
        {
            SyncChrootDns(dns);
            LumosTimeSync.TriggerBackgroundSync();
        }

        // Cross-check kernel sysfs flags if wpo-wifi.txt hasn't been populated yet
        if (ifacePresent && !radioOn && !File.Exists(WifiStatePath))
        {
            radioOn = ReadSysfsInterfaceUp("wlan0");
        }

        List<WifiAccessPoint> sortedAps = [.. apMap.Values];
        sortedAps.Sort((a, b) =>
        {
            if (isConnected && a.Ssid.Equals(connSsid, StringComparison.Ordinal)) return -1;
            if (isConnected && b.Ssid.Equals(connSsid, StringComparison.Ordinal)) return 1;
            return b.SignalDbm.CompareTo(a.SignalDbm);
        });

        String label = connState switch
        {
            "CONNECTED" when !String.IsNullOrEmpty(connSsid) => $"Connected to {connSsid}",
            "ASSOCIATING" => $"Connecting to {connSsid}...",
            "DHCP" => $"Obtaining IP for {connSsid}...",
            "FAILED" => $"Could not connect to {connSsid}",
            "NO_DHCP" => $"{connSsid} · No IP address",
            _ => isScanning ? "Scanning..." : (radioOn ? "On" : "Off")
        };

        return new WifiLiveSnapshot(
            ifacePresent,
            radioOn,
            isScanning,
            isConnecting,
            isConnected,
            label,
            connSsid,
            ip,
            gw,
            dns,
            ping,
            detail,
            sortedAps);
    }

    public static void SyncChrootDns(String dnsIp)
    {
        String target = String.IsNullOrWhiteSpace(dnsIp) ? "1.1.1.1" : dnsIp.Trim();
        if (String.Equals(_lastSyncedDns, target, StringComparison.Ordinal) && File.Exists(ResolvConfPath))
        {
            return;
        }

        try
        {
            StringBuilder sb = new();
            sb.AppendLine("options timeout:1 attempts:2");
            sb.Append("nameserver ").AppendLine(target);
            if (!String.Equals(target, "1.1.1.1", StringComparison.Ordinal)) sb.AppendLine("nameserver 1.1.1.1");
            if (!String.Equals(target, "8.8.8.8", StringComparison.Ordinal)) sb.AppendLine("nameserver 8.8.8.8");
            File.WriteAllText(ResolvConfPath, sb.ToString());
            _lastSyncedDns = target;
            DisableWifiPowerSave("wlan0");
        }
        catch { }
    }

    /// <summary>
    /// Disables IEEE 802.11 power-save (e.g. WCN3680 BMPS) via Linux WEXT SIOCSIWPOWER so idle Wi-Fi
    /// never stalls ARP/DNS responses on MSM8974 wcn36xx silicon.
    /// </summary>
    private static unsafe void DisableWifiPowerSave(String iface)
    {
        if (!OperatingSystem.IsLinux()) return;
        Int32 sock = NativeLinuxInterop.Socket(2 /* AF_INET */, 2 /* SOCK_DGRAM */, 0);
        if (sock < 0) return;
        try
        {
            Byte* wrq = stackalloc Byte[32];
            for (Int32 i = 0; i < 32; i++) wrq[i] = 0;
            Byte[] nameBytes = Encoding.ASCII.GetBytes(iface);
            Int32 copyLen = Math.Min(15, nameBytes.Length);
            for (Int32 i = 0; i < copyLen; i++) wrq[i] = nameBytes[i];
            wrq[21] = 1; // struct iw_param.disabled = 1
            _ = NativeLinuxInterop.IoctlInt(sock, 0x8B2CU /* SIOCSIWPOWER */, (IntPtr)wrq);
        }
        catch { }
        finally
        {
            _ = NativeLinuxInterop.Close(sock);
        }
    }

    private static Boolean ReadSysfsInterfaceUp(String iface)
    {
        try
        {
            String flagsPath = $"/sys/class/net/{iface}/flags";
            if (!File.Exists(flagsPath)) return false;
            String raw = File.ReadAllText(flagsPath, Encoding.UTF8).Trim();
            if (raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
                Int32.TryParse(raw[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out Int32 flags))
            {
                return (flags & 0x1) != 0; // IFF_UP
            }
        }
        catch { }

        return false;
    }

    private static Int32 ParseLeadingInt(String text, Int32 fallback)
    {
        String s = text.Trim();
        Int32 end = 0;
        if (end < s.Length && (s[end] == '-' || s[end] == '+')) end++;
        while (end < s.Length && Char.IsDigit(s[end])) end++;
        if (end > 0 && Int32.TryParse(s[..end], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 v))
        {
            return v;
        }

        return fallback;
    }

    private static void SendDaemonRequest(String cmd)
    {
        if (!OperatingSystem.IsLinux()) return;
        try
        {
            // Atomic temp-file rename prevents wpo-init (50ms poll) from ever seeing a partial command
            File.WriteAllText(ReqTmpPath, cmd + "\n");
            File.Move(ReqTmpPath, ReqPath, overwrite: true);
        }
        catch
        {
            try { File.WriteAllText(ReqPath, cmd + "\n"); } catch { }
        }
    }
}
