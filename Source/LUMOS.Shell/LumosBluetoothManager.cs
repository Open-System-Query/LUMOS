using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace LUMOS.Shell;

internal sealed record StoredBluetoothDevice(
    String Address,
    String Name,
    UInt32 ClassOfDevice,
    Byte AddressType,
    Boolean IsPaired,
    Byte LinkKeyType,
    String LinkKeyHex);

/// <summary>
/// Pure .NET 11 NativeAOT Linux Bluetooth controller using kernel sysfs,
/// Management API (HCI_CHANNEL_CONTROL), raw HCI sockets (HCIINQUIRY + HCI_Remote_Name_Request),
/// persisted pairing/name database, and direct L2CAP/AVDTP A2DP audio streaming.
/// </summary>
internal static unsafe class LumosBluetoothManager
{
    private const String DevicesStorePath = "/data/lumos/bt_devices.cfg";

    private const Int32 AfBluetooth = 31;
    private const Int32 SockRaw = 3;
    private const Int32 BtProtoHci = 1;
    private const Int32 SolHci = 0;
    private const Int32 HciFilterOpt = 2;

    private const UInt16 HciDevNone = 0xFFFF;
    private const UInt16 HciChannelRaw = 0;
    private const UInt16 HciChannelControl = 3;

    // Linux ARMv7/ARM64/x86_64 <net/bluetooth/hci_sock.h> ioctl constants
    public const UInt32 HCIDEVUP = 0x400448C9U;
    public const UInt32 HCIDEVDOWN = 0x400448CAU;
    public const UInt32 HCIGETDEVINFO = 0x800448D3U;
    public const UInt32 HCIINQUIRY = 0x800448F0U;
    private const UInt32 HCI_UP_BIT = 1U << 0;

    // Linux Kernel Bluetooth Management API opcodes & events (<net/bluetooth/mgmt.h>)
    private const UInt16 MgmtOpReadInfo = 0x0004;
    private const UInt16 MgmtOpSetPowered = 0x0005;
    private const UInt16 MgmtOpSetConnectable = 0x0007;
    private const UInt16 MgmtOpSetBondable = 0x0009;
    private const UInt16 MgmtOpSetSsp = 0x000B;
    private const UInt16 MgmtOpSetLocalName = 0x000F;
    private const UInt16 MgmtOpLoadLinkKeys = 0x0012;
    private const UInt16 MgmtOpPinCodeReply = 0x0016;
    private const UInt16 MgmtOpSetIoCapability = 0x0018;
    private const UInt16 MgmtOpPairDevice = 0x0019;
    private const UInt16 MgmtOpUnpairDevice = 0x001B;
    private const UInt16 MgmtOpUserConfirmReply = 0x001C;
    private const UInt16 MgmtOpStartDiscovery = 0x0023;
    private const UInt16 MgmtOpStopDiscovery = 0x0024;

    private const UInt16 MgmtEvCmdComplete = 0x0001;
    private const UInt16 MgmtEvCmdStatus = 0x0002;
    private const UInt16 MgmtEvNewLinkKey = 0x0009;
    private const UInt16 MgmtEvDeviceConnected = 0x000B;
    private const UInt16 MgmtEvDeviceDisconnected = 0x000C;
    private const UInt16 MgmtEvPinCodeRequest = 0x000E;
    private const UInt16 MgmtEvUserConfirmRequest = 0x000F;
    private const UInt16 MgmtEvAuthFailed = 0x0011;
    private const UInt16 MgmtEvDeviceFound = 0x0012;
    private const UInt16 MgmtEvDiscovering = 0x0013;

    [StructLayout(LayoutKind.Sequential)]
    private struct SockAddrHci
    {
        public UInt16 Family;
        public UInt16 Dev;
        public UInt16 Channel;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HciFilterStruct
    {
        public UInt32 TypeMask;
        public UInt32 EventMask0;
        public UInt32 EventMask1;
        public UInt16 Opcode;
        public UInt16 Pad;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HciDevStats
    {
        public UInt32 ErrRx;
        public UInt32 ErrTx;
        public UInt32 CmdTx;
        public UInt32 EvtRx;
        public UInt32 AclTx;
        public UInt32 AclRx;
        public UInt32 ScoTx;
        public UInt32 ScoRx;
        public UInt32 ByteRx;
        public UInt32 ByteTx;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HciDevInfo
    {
        public UInt16 DevId;
        public fixed Byte Name[8];
        public fixed Byte BdAddr[6];
        public UInt32 Flags;
        public Byte Type;
        public fixed Byte Features[8];
        public UInt32 PktType;
        public UInt32 LinkPolicy;
        public UInt32 LinkMode;
        public UInt16 AclMtu;
        public UInt16 AclPkts;
        public UInt16 ScoMtu;
        public UInt16 ScoPkts;
        public HciDevStats Stat;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HciInquiryReq
    {
        public UInt16 DevId;
        public UInt16 Flags;
        public fixed Byte Lap[3];
        public Byte Length;
        public Byte NumRsp;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct InquiryInfo
    {
        public fixed Byte BdAddr[6];
        public Byte PscanRepMode;
        public Byte PscanPeriodMode;
        public Byte PscanMode;
        public fixed Byte DevClass[3];
        public UInt16 ClockOffset;
    }

    private sealed class TrackedDevice
    {
        public String Address = String.Empty;
        public String Name = String.Empty;
        public UInt32 ClassOfDevice;
        public Byte AddressType;
        public Boolean IsPaired;
        public Boolean IsConnected;
        public Boolean IsConnecting;
        public Boolean HasAudioSinkUuid;
        public Int32 Rssi;
        public Byte LinkKeyType;
        public String LinkKeyHex = String.Empty;

        public Boolean IsAudioSink => HasAudioSinkUuid || IsAudioClassOfDevice(ClassOfDevice);
    }

    private static readonly Object Sync = new();
    private static readonly Dictionary<String, TrackedDevice> Devices = new(StringComparer.OrdinalIgnoreCase);
    private static Boolean _storeLoaded;
    private static Boolean _isScanning;
    private static Boolean _mgmtDiscovering;
    private static String _lastScanNote = String.Empty;
    private static String _activeError = String.Empty;
    private static Int32 _mgmtFd = -1;
    private static Thread? _mgmtThread;
    private static volatile Boolean _mgmtRunning;
    private static ManualResetEventSlim? _pairWait;
    private static Byte _lastPairStatus = 0xFF;

    /// <summary>Raised with (address, displayName) when an A2DP audio device connects, or (null, null) when disconnected.</summary>
    public static event Action<String?, String?>? AudioConnectionChanged;

    public static BluetoothLiveSnapshot ReadSnapshot()
    {
        lock (Sync)
        {
            EnsureStoreLoadedLocked();
        }

        if (!OperatingSystem.IsLinux())
        {
            return new BluetoothLiveSnapshot(
                HasAdapter: false,
                AdapterName: "hci0",
                BdAddress: "00:00:00:00:00:00",
                IsEnabled: false,
                IsUp: false,
                IsScanning: false,
                StatusText: "No Bluetooth hardware",
                Discovered: BuildSortedDeviceList(),
                ConnectedAudioAddress: LumosBluetoothA2dpStreamer.ConnectedAddress,
                ConnectedAudioName: LumosBluetoothA2dpStreamer.ConnectedName,
                ActiveError: String.IsNullOrEmpty(_activeError) ? null : _activeError);
        }

        Boolean hasAdapter = Directory.Exists("/sys/class/bluetooth/hci0");
        if (!hasAdapter)
        {
            return new BluetoothLiveSnapshot(
                HasAdapter: false,
                AdapterName: "none",
                BdAddress: "-",
                IsEnabled: false,
                IsUp: false,
                IsScanning: false,
                StatusText: "No Bluetooth adapter",
                Discovered: BuildSortedDeviceList());
        }

        String? rfkillPath = FindBluetoothRfkillPath();
        Boolean rfkillUnblocked = ReadRfkillUnblocked(rfkillPath);
        Boolean hciUp = false;
        String bdAddr = ReadDeviceTreeBdAddress();

        Int32 sock = NativeLinuxInterop.Socket(AfBluetooth, SockRaw, BtProtoHci);
        if (sock >= 0)
        {
            try
            {
                HciDevInfo info = default;
                info.DevId = 0;
                if (NativeLinuxInterop.Ioctl(sock, HCIGETDEVINFO, &info) >= 0)
                {
                    hciUp = (info.Flags & HCI_UP_BIT) != 0;
                    String liveAddr = FormatBdAddr(info.BdAddr);
                    if (liveAddr != "00:00:00:00:00:00")
                    {
                        bdAddr = liveAddr;
                    }
                }
            }
            finally
            {
                NativeLinuxInterop.Close(sock);
            }
        }

        Boolean enabled = rfkillUnblocked && hciUp;
        String? connectedAddr = LumosBluetoothA2dpStreamer.ConnectedAddress;
        String? connectedName = LumosBluetoothA2dpStreamer.ConnectedName;
        Boolean scanning;
        String scanNote;
        String errText;
        lock (Sync)
        {
            scanning = _isScanning || _mgmtDiscovering;
            scanNote = _lastScanNote;
            errText = _activeError;
        }

        List<BluetoothDiscoveredDevice> list = BuildSortedDeviceList();
        String statusText;
        if (!enabled)
        {
            statusText = "Off";
        }
        else if (scanning)
        {
            statusText = "Scanning nearby devices...";
        }
        else if (!String.IsNullOrEmpty(connectedName))
        {
            statusText = $"Connected to {connectedName}";
        }
        else
        {
            statusText = String.IsNullOrEmpty(scanNote) ? $"On · {bdAddr}" : scanNote;
        }

        return new BluetoothLiveSnapshot(
            HasAdapter: true,
            AdapterName: "hci0",
            BdAddress: bdAddr,
            IsEnabled: enabled,
            IsUp: hciUp,
            IsScanning: scanning,
            StatusText: statusText,
            Discovered: list,
            ConnectedAudioAddress: connectedAddr,
            ConnectedAudioName: connectedName,
            ActiveError: String.IsNullOrEmpty(errText) ? null : errText);
    }

    public static Boolean SetEnabled(Boolean enable)
    {
        if (!OperatingSystem.IsLinux() || !Directory.Exists("/sys/class/bluetooth/hci0"))
        {
            return false;
        }

        String? rfkillPath = FindBluetoothRfkillPath();
        if (enable && rfkillPath is not null)
        {
            TryWriteText(Path.Combine(rfkillPath, "soft"), "0\n");
            Thread.Sleep(50);
        }

        Boolean ok = false;
        if (enable)
        {
            EnsureMgmtStarted();
            if (_mgmtFd >= 0)
            {
                ConfigureAdapterViaMgmt();
                ok = SendMgmtBool(MgmtOpSetPowered, 0, true);
                Thread.Sleep(120);
            }
        }
        else
        {
            LumosBluetoothA2dpStreamer.DisconnectActive();
            AudioConnectionChanged?.Invoke(null, null);
            if (_mgmtFd >= 0)
            {
                _ = SendMgmtBool(MgmtOpSetPowered, 0, false);
            }
        }

        Int32 sock = NativeLinuxInterop.Socket(AfBluetooth, SockRaw, BtProtoHci);
        if (sock >= 0)
        {
            try
            {
                Int32 rc = NativeLinuxInterop.IoctlInt(sock, enable ? HCIDEVUP : HCIDEVDOWN, IntPtr.Zero);
                Int32 err = Marshal.GetLastPInvokeError();
                if (rc >= 0 || err == 114) // EALREADY
                {
                    ok = true;
                }
            }
            finally
            {
                NativeLinuxInterop.Close(sock);
            }
        }

        if (!enable && rfkillPath is not null)
        {
            TryWriteText(Path.Combine(rfkillPath, "soft"), "1\n");
            ok = true;
            lock (Sync)
            {
                foreach (TrackedDevice d in Devices.Values)
                {
                    d.IsConnected = false;
                    d.IsConnecting = false;
                }

                _lastScanNote = String.Empty;
                _activeError = String.Empty;
            }
        }

        return ok;
    }

    public static void StartInquiryScanAsync()
    {
        if (!OperatingSystem.IsLinux() || !Directory.Exists("/sys/class/bluetooth/hci0"))
        {
            return;
        }

        lock (Sync)
        {
            EnsureStoreLoadedLocked();
            if (_isScanning)
            {
                return;
            }

            _isScanning = true;
            _activeError = String.Empty;
            _lastScanNote = "Scanning nearby devices...";
        }

        Thread worker = new(RunInquiryScanWorker)
        {
            IsBackground = true,
            Name = "lumos-bt-scan"
        };
        worker.Start();
    }

    public static void ConnectDeviceAsync(String address)
    {
        if (String.IsNullOrWhiteSpace(address) || !OperatingSystem.IsLinux())
        {
            return;
        }

        String normalized = address.Trim().ToUpperInvariant();
        lock (Sync)
        {
            EnsureStoreLoadedLocked();
            _activeError = String.Empty;
            if (!Devices.TryGetValue(normalized, out TrackedDevice? dev))
            {
                dev = new TrackedDevice { Address = normalized };
                Devices[normalized] = dev;
            }

            if (dev.IsConnecting)
            {
                return;
            }

            dev.IsConnecting = true;
        }

        Thread worker = new(() => RunConnectWorker(normalized))
        {
            IsBackground = true,
            Name = "lumos-bt-connect"
        };
        worker.Start();
    }

    public static void DisconnectDevice(String address)
    {
        String normalized = address.Trim().ToUpperInvariant();
        if (String.Equals(LumosBluetoothA2dpStreamer.ConnectedAddress, normalized, StringComparison.OrdinalIgnoreCase))
        {
            LumosBluetoothA2dpStreamer.DisconnectActive();
        }

        lock (Sync)
        {
            if (Devices.TryGetValue(normalized, out TrackedDevice? d))
            {
                d.IsConnected = false;
                d.IsConnecting = false;
            }

            _activeError = String.Empty;
        }

        AudioConnectionChanged?.Invoke(null, null);
    }

    public static void ForgetDevice(String address)
    {
        String normalized = address.Trim().ToUpperInvariant();
        DisconnectDevice(normalized);

        if (_mgmtFd >= 0 && LumosBluetoothA2dpStreamer.TryParseBdAddrLe(normalized, out Byte[] bdLe))
        {
            Byte[] param = new Byte[8];
            bdLe.CopyTo(param, 0);
            param[6] = 0; // BDADDR_BREDR
            param[7] = 1; // disconnect = 1
            SendMgmtCommand(MgmtOpUnpairDevice, 0, param);
        }

        lock (Sync)
        {
            EnsureStoreLoadedLocked();
            Devices.Remove(normalized);
            SaveStoreLocked();
        }
    }

    /// <summary>
    /// Parses Extended Inquiry Response (EIR) / BLE Advertising Data LTV structures.
    /// Extracts Friendly Local Name (0x09 Complete or 0x08 Shortened), Class of Device (0x0D),
    /// and whether Audio Sink / Headset / Handsfree UUIDs (0x110B, 0x1108, 0x111E, 0x110D) are advertised.
    /// </summary>
    public static void ParseEirAndAdData(ReadOnlySpan<Byte> data, out String name, out UInt32 cod, out Boolean hasAudioSinkUuid)
    {
        name = String.Empty;
        String shortName = String.Empty;
        cod = 0;
        hasAudioSinkUuid = false;

        Int32 idx = 0;
        while (idx < data.Length)
        {
            Byte len = data[idx++];
            if (len == 0 || idx >= data.Length)
            {
                break;
            }

            Int32 payloadLen = Math.Min(len - 1, data.Length - idx - 1);
            Byte type = data[idx];
            ReadOnlySpan<Byte> field = payloadLen > 0 ? data.Slice(idx + 1, payloadLen) : ReadOnlySpan<Byte>.Empty;
            idx += 1 + payloadLen;

            switch (type)
            {
                case 0x09: // Complete Local Name
                    if (field.Length > 0)
                    {
                        String n = DecodeUtf8TrimNull(field);
                        if (!String.IsNullOrWhiteSpace(n))
                        {
                            name = n;
                        }
                    }

                    break;
                case 0x08: // Shortened Local Name
                    if (field.Length > 0 && String.IsNullOrEmpty(shortName))
                    {
                        shortName = DecodeUtf8TrimNull(field);
                    }

                    break;
                case 0x0D: // Class of Device (3 bytes)
                    if (field.Length >= 3)
                    {
                        cod = (UInt32)field[0] | ((UInt32)field[1] << 8) | ((UInt32)field[2] << 16);
                    }

                    break;
                case 0x02: // Incomplete List of 16-bit Service Class UUIDs
                case 0x03: // Complete List of 16-bit Service Class UUIDs
                    for (Int32 u = 0; u + 1 < field.Length; u += 2)
                    {
                        UInt16 uuid = BinaryPrimitives.ReadUInt16LittleEndian(field.Slice(u, 2));
                        if (uuid is 0x110B or 0x1108 or 0x111E or 0x110D)
                        {
                            hasAudioSinkUuid = true;
                        }
                    }

                    break;
            }
        }

        if (String.IsNullOrEmpty(name) && !String.IsNullOrEmpty(shortName))
        {
            name = shortName;
        }
    }

    public static Boolean IsAudioClassOfDevice(UInt32 cod)
    {
        UInt32 major = (cod >> 8) & 0x1FU;
        Boolean serviceAudioOrRendering = (cod & 0x240000U) != 0U;
        return major == 4U || serviceAudioOrRendering;
    }

    public static String DescribeDeviceClass(UInt32 cod)
    {
        UInt32 major = (cod >> 8) & 0x1FU;
        UInt32 minor = (cod >> 2) & 0x3FU;
        if (major == 4U)
        {
            return minor switch
            {
                1 or 2 or 6 => "Headphones",
                4 or 5 or 7 or 8 or 9 => "Speaker",
                10 => "Car audio",
                _ => "Audio device"
            };
        }

        return major switch
        {
            1 => "Computer",
            2 => "Phone",
            3 => "Network",
            5 => "Input peripheral",
            6 => "Imaging",
            7 => "Wearable",
            _ => "Bluetooth device"
        };
    }

    internal static List<StoredBluetoothDevice> ParseStoredDevices(String text)
    {
        List<StoredBluetoothDevice> result = [];
        if (String.IsNullOrWhiteSpace(text))
        {
            return result;
        }

        String[] lines = text.Split('\n');
        for (Int32 i = 0; i < lines.Length; i++)
        {
            String line = lines[i].Trim();
            if (line.Length == 0 || line[0] == '#') continue;

            String[] parts = line.Split('|');
            if (parts.Length < 5) continue;

            String addr = parts[0].Trim().ToUpperInvariant();
            if (addr.Length < 17) continue;

            String name = Uri.UnescapeDataString(parts[1]);
            _ = UInt32.TryParse(parts[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out UInt32 cod);
            _ = Byte.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out Byte addrType);
            Boolean paired = parts[4] == "1";
            Byte lkType = parts.Length >= 6 && Byte.TryParse(parts[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out Byte lkt) ? lkt : (Byte)0;
            String lkHex = parts.Length >= 7 ? parts[6].Trim().ToUpperInvariant() : String.Empty;
            result.Add(new StoredBluetoothDevice(addr, name, cod, addrType, paired, lkType, lkHex));
        }

        return result;
    }

    internal static String SerializeStoredDevices(IEnumerable<StoredBluetoothDevice> list)
    {
        StringBuilder sb = new();
        foreach (StoredBluetoothDevice d in list)
        {
            sb.Append(d.Address.ToUpperInvariant()).Append('|')
              .Append(Uri.EscapeDataString(d.Name ?? String.Empty)).Append('|')
              .Append(d.ClassOfDevice.ToString("X6", CultureInfo.InvariantCulture)).Append('|')
              .Append(d.AddressType.ToString(CultureInfo.InvariantCulture)).Append('|')
              .Append(d.IsPaired ? '1' : '0').Append('|')
              .Append(d.LinkKeyType.ToString(CultureInfo.InvariantCulture)).Append('|')
              .Append(d.LinkKeyHex ?? String.Empty).Append('\n');
        }

        return sb.ToString();
    }

    private static void RunInquiryScanWorker()
    {
        String note = "Scan complete";
        try
        {
            SetEnabled(true);

            // 1. Start Kernel Mgmt discovery (BR/EDR + BLE with live EIR/AD friendly names!)
            if (_mgmtFd >= 0)
            {
                lock (Sync)
                {
                    _mgmtDiscovering = true;
                }

                SendMgmtCommand(MgmtOpStartDiscovery, 0, [0x07]); // BR/EDR + LE
                Thread.Sleep(5500);
                SendMgmtCommand(MgmtOpStopDiscovery, 0, [0x07]);
                Thread.Sleep(350);
            }

            // 2. Also run HCI Inquiry for classic devices & fetch missing remote names over HCI
            List<(String Addr, Byte[] AddrLe, UInt32 Cod, UInt16 ClockOff, Byte RepMode)> needNames = [];
            Int32 hciSock = NativeLinuxInterop.Socket(AfBluetooth, SockRaw, BtProtoHci);
            if (hciSock >= 0)
            {
                try
                {
                    const Int32 MaxRsp = 24;
                    Int32 reqSize = sizeof(HciInquiryReq);
                    Int32 infoSize = sizeof(InquiryInfo);
                    Byte[] buf = new Byte[reqSize + (MaxRsp * infoSize)];
                    fixed (Byte* pBuf = buf)
                    {
                        HciInquiryReq* req = (HciInquiryReq*)pBuf;
                        req->DevId = 0;
                        req->Flags = 0x0001; // IREQ_CACHE_FLUSH
                        req->Lap[0] = 0x33;
                        req->Lap[1] = 0x8B;
                        req->Lap[2] = 0x9E;
                        req->Length = 4; // ~5.1s BR/EDR inquiry
                        req->NumRsp = MaxRsp;

                        if (NativeLinuxInterop.Ioctl(hciSock, HCIINQUIRY, pBuf) >= 0)
                        {
                            Int32 count = Math.Clamp(req->NumRsp, (Byte)0, (Byte)MaxRsp);
                            InquiryInfo* infos = (InquiryInfo*)(pBuf + reqSize);
                            lock (Sync)
                            {
                                for (Int32 i = 0; i < count; i++)
                                {
                                    String addr = FormatBdAddr(infos[i].BdAddr);
                                    UInt32 cod = (UInt32)infos[i].DevClass[0]
                                                 | ((UInt32)infos[i].DevClass[1] << 8)
                                                 | ((UInt32)infos[i].DevClass[2] << 16);
                                    if (!Devices.TryGetValue(addr, out TrackedDevice? td))
                                    {
                                        td = new TrackedDevice { Address = addr };
                                        Devices[addr] = td;
                                    }

                                    if (cod != 0) td.ClassOfDevice = cod;
                                    td.AddressType = 0;

                                    if (String.IsNullOrWhiteSpace(td.Name))
                                    {
                                        Byte[] le = new Byte[6];
                                        for (Int32 k = 0; k < 6; k++) le[k] = infos[i].BdAddr[k];
                                        needNames.Add((addr, le, cod, infos[i].ClockOffset, infos[i].PscanRepMode));
                                    }
                                }
                            }
                        }
                    }
                }
                finally
                {
                    NativeLinuxInterop.Close(hciSock);
                }
            }

            // Collect any remaining unnamed BR/EDR devices found via Mgmt EIR without friendly names
            lock (Sync)
            {
                foreach (TrackedDevice d in Devices.Values)
                {
                    if (d.AddressType == 0 &&
                        String.IsNullOrWhiteSpace(d.Name) &&
                        LumosBluetoothA2dpStreamer.TryParseBdAddrLe(d.Address, out Byte[] le) &&
                        !needNames.Any(n => String.Equals(n.Addr, d.Address, StringComparison.OrdinalIgnoreCase)))
                    {
                        needNames.Add((d.Address, le, d.ClassOfDevice, 0, 1));
                    }
                }
            }

            // 3. Query real remote names via HCI_Remote_Name_Request for unnamed BR/EDR devices
            for (Int32 i = 0; i < needNames.Count && i < 10; i++)
            {
                if (TryQueryRemoteNameHci(needNames[i].AddrLe, needNames[i].RepMode, needNames[i].ClockOff, out String resolvedName) &&
                    !String.IsNullOrWhiteSpace(resolvedName))
                {
                    lock (Sync)
                    {
                        if (Devices.TryGetValue(needNames[i].Addr, out TrackedDevice? td))
                        {
                            td.Name = resolvedName;
                        }
                    }
                }
            }

            Int32 devCount;
            lock (Sync)
            {
                SaveStoreLocked();
                devCount = Devices.Count;
            }

            note = devCount == 0
                ? "No nearby Bluetooth devices found"
                : $"Found {devCount} Bluetooth device{(devCount == 1 ? String.Empty : "s")}";
        }
        catch
        {
            note = "Bluetooth scan error";
        }
        finally
        {
            lock (Sync)
            {
                _mgmtDiscovering = false;
                _lastScanNote = note;
                _isScanning = false;
            }
        }
    }

    private static Boolean TryQueryRemoteNameHci(Byte[] bdAddrLe, Byte pscanRepMode, UInt16 clockOffset, out String remoteName)
    {
        remoteName = String.Empty;
        Int32 sock = NativeLinuxInterop.Socket(AfBluetooth, SockRaw, BtProtoHci);
        if (sock < 0)
        {
            return false;
        }

        try
        {
            SockAddrHci addr = new()
            {
                Family = (UInt16)AfBluetooth,
                Dev = 0,
                Channel = HciChannelRaw
            };
            if (NativeLinuxInterop.Bind(sock, &addr, (UInt32)sizeof(SockAddrHci)) < 0)
            {
                return false;
            }

            HciFilterStruct flt = new()
            {
                TypeMask = 1U << 4, // HCI_EVENT_PKT
                EventMask0 = (1U << 0x07) | (1U << 0x0F), // EVT_REMOTE_NAME_REQ_COMPLETE | EVT_CMD_STATUS
                EventMask1 = 0,
                Opcode = 0
            };
            _ = NativeLinuxInterop.SetSockOpt(sock, SolHci, HciFilterOpt, &flt, (UInt32)sizeof(HciFilterStruct));

            Byte[] cmd = new Byte[14];
            cmd[0] = 0x01; // HCI_COMMAND_PKT
            BinaryPrimitives.WriteUInt16LittleEndian(cmd.AsSpan(1, 2), 0x0419); // HCI_Remote_Name_Request
            cmd[3] = 10;
            bdAddrLe.AsSpan(0, 6).CopyTo(cmd.AsSpan(4, 6));
            cmd[10] = pscanRepMode;
            cmd[11] = 0x00;
            BinaryPrimitives.WriteUInt16LittleEndian(cmd.AsSpan(12, 2), clockOffset);

            fixed (Byte* pCmd = cmd)
            {
                if (NativeLinuxInterop.Write(sock, pCmd, (UIntPtr)cmd.Length) <= 0)
                {
                    return false;
                }
            }

            Byte[] evt = new Byte[300];
            Int64 deadline = Environment.TickCount64 + 2600;
            while (Environment.TickCount64 < deadline)
            {
                NativeLinuxInterop.PollFd pfd = new() { Fd = sock, Events = NativeLinuxInterop.POLLIN };
                Int32 prc = NativeLinuxInterop.Poll(&pfd, 1, 350);
                if (prc <= 0) continue;

                fixed (Byte* pEvt = evt)
                {
                    IntPtr got = NativeLinuxInterop.Read(sock, pEvt, (UIntPtr)evt.Length);
                    Int32 n = (Int32)got;
                    if (n >= 11 && evt[0] == 0x04 && evt[1] == 0x07)
                    {
                        Byte status = evt[3];
                        if (status == 0 && evt.AsSpan(4, 6).SequenceEqual(bdAddrLe.AsSpan(0, 6)))
                        {
                            remoteName = DecodeUtf8TrimNull(evt.AsSpan(10, Math.Min(248, n - 10)));
                            return !String.IsNullOrWhiteSpace(remoteName);
                        }

                        if (evt.AsSpan(4, 6).SequenceEqual(bdAddrLe.AsSpan(0, 6)))
                        {
                            return false;
                        }
                    }
                }
            }

            return false;
        }
        finally
        {
            NativeLinuxInterop.Close(sock);
        }
    }

    private static void RunConnectWorker(String address)
    {
        try
        {
            SetEnabled(true);
            EnsureMgmtStarted();

            Boolean isPaired;
            Byte addrType;
            String displayName;
            lock (Sync)
            {
                TrackedDevice td = Devices[address];
                isPaired = td.IsPaired && !String.IsNullOrEmpty(td.LinkKeyHex);
                addrType = td.AddressType;
                displayName = String.IsNullOrWhiteSpace(td.Name) ? DescribeDeviceClass(td.ClassOfDevice) : td.Name;
            }

            // Step 1: Pair via kernel Mgmt if not yet bonded (JustWorks / NoInputNoOutput SSP auto-confirmed)
            if (!isPaired && _mgmtFd >= 0 && LumosBluetoothA2dpStreamer.TryParseBdAddrLe(address, out Byte[] bdLe))
            {
                ManualResetEventSlim wait = new(false);
                lock (Sync)
                {
                    _lastPairStatus = 0xFF;
                    _pairWait = wait;
                }

                Byte[] pairReq = new Byte[8];
                bdLe.CopyTo(pairReq, 0);
                pairReq[6] = addrType;
                pairReq[7] = 3; // NoInputNoOutput
                SendMgmtCommand(MgmtOpPairDevice, 0, pairReq);

                wait.Wait(10000);
                lock (Sync)
                {
                    _pairWait = null;
                    if (Devices.TryGetValue(address, out TrackedDevice? updated))
                    {
                        updated.IsPaired |= (_lastPairStatus == 0 || _lastPairStatus == 0x13 /* Already paired */);
                    }
                }

                wait.Dispose();
            }

            // Refresh real name before opening A2DP if still missing
            lock (Sync)
            {
                if (Devices.TryGetValue(address, out TrackedDevice? d) &&
                    String.IsNullOrWhiteSpace(d.Name) &&
                    LumosBluetoothA2dpStreamer.TryParseBdAddrLe(address, out Byte[] le))
                {
                    if (TryQueryRemoteNameHci(le, 1, 0, out String resolved) && !String.IsNullOrWhiteSpace(resolved))
                    {
                        d.Name = resolved;
                    }
                }

                if (Devices.TryGetValue(address, out TrackedDevice? d2))
                {
                    displayName = String.IsNullOrWhiteSpace(d2.Name) ? address : d2.Name;
                }
            }

            // Step 2: Establish L2CAP + AVDTP SBC Audio stream
            Boolean ok = LumosBluetoothA2dpStreamer.ConnectActive(
                address,
                displayName,
                onDisconnected: () =>
                {
                    lock (Sync)
                    {
                        if (Devices.TryGetValue(address, out TrackedDevice? d))
                        {
                            d.IsConnected = false;
                            d.IsConnecting = false;
                        }
                    }

                    AudioConnectionChanged?.Invoke(null, null);
                },
                out String err);

            lock (Sync)
            {
                foreach (TrackedDevice d in Devices.Values)
                {
                    d.IsConnected = false;
                }

                if (Devices.TryGetValue(address, out TrackedDevice? td))
                {
                    td.IsConnecting = false;
                    td.IsConnected = ok;
                    if (ok)
                    {
                        td.IsPaired = true;
                        SaveStoreLocked();
                    }
                }

                _activeError = ok ? String.Empty : err;
            }

            if (ok)
            {
                AudioConnectionChanged?.Invoke(address, displayName);
            }
        }
        catch
        {
            lock (Sync)
            {
                if (Devices.TryGetValue(address, out TrackedDevice? td))
                {
                    td.IsConnecting = false;
                    td.IsConnected = false;
                }

                _activeError = "Bluetooth connection failed";
            }
        }
    }

    private static void EnsureMgmtStarted()
    {
        if (!OperatingSystem.IsLinux()) return;
        lock (Sync)
        {
            if (_mgmtRunning && _mgmtFd >= 0) return;

            Int32 fd = NativeLinuxInterop.Socket(AfBluetooth, SockRaw, BtProtoHci);
            if (fd < 0) return;

            SockAddrHci addr = new()
            {
                Family = (UInt16)AfBluetooth,
                Dev = HciDevNone,
                Channel = HciChannelControl
            };
            if (NativeLinuxInterop.Bind(fd, &addr, (UInt32)sizeof(SockAddrHci)) < 0)
            {
                NativeLinuxInterop.Close(fd);
                return;
            }

            _mgmtFd = fd;
            _mgmtRunning = true;
            _mgmtThread = new Thread(MgmtEventLoop)
            {
                IsBackground = true,
                Name = "lumos-bt-mgmt"
            };
            _mgmtThread.Start();
        }
    }

    private static void ConfigureAdapterViaMgmt()
    {
        _ = SendMgmtBool(MgmtOpSetSsp, 0, true);
        _ = SendMgmtBool(MgmtOpSetBondable, 0, true);
        _ = SendMgmtBool(MgmtOpSetConnectable, 0, true);
        _ = SendMgmtCommand(MgmtOpSetIoCapability, 0, [3]); // NoInputNoOutput

        Byte[] nameParam = new Byte[260];
        Encoding.UTF8.GetBytes("LUMOS Phone", nameParam.AsSpan(0, 248));
        Encoding.UTF8.GetBytes("LUMOS", nameParam.AsSpan(249, 10));
        _ = SendMgmtCommand(MgmtOpSetLocalName, 0, nameParam);

        LoadStoredLinkKeysIntoMgmt();
        _ = SendMgmtCommand(MgmtOpReadInfo, 0, []);
    }

    private static void LoadStoredLinkKeysIntoMgmt()
    {
        List<TrackedDevice> withKeys = [];
        lock (Sync)
        {
            EnsureStoreLoadedLocked();
            foreach (TrackedDevice d in Devices.Values)
            {
                if (d.IsPaired &&
                    !String.IsNullOrEmpty(d.LinkKeyHex) &&
                    d.LinkKeyHex.Length == 32 &&
                    LumosBluetoothA2dpStreamer.TryParseBdAddrLe(d.Address, out _))
                {
                    withKeys.Add(d);
                }
            }
        }

        if (withKeys.Count == 0) return;

        Byte[] payload = new Byte[3 + (withKeys.Count * 25)];
        payload[0] = 0; // debug_keys = 0
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(1, 2), (UInt16)withKeys.Count);

        Int32 off = 3;
        for (Int32 i = 0; i < withKeys.Count; i++)
        {
            TrackedDevice d = withKeys[i];
            LumosBluetoothA2dpStreamer.TryParseBdAddrLe(d.Address, out Byte[] bdLe);
            bdLe.CopyTo(payload, off);
            payload[off + 6] = d.AddressType;
            payload[off + 7] = d.LinkKeyType;
            for (Int32 b = 0; b < 16; b++)
            {
                payload[off + 8 + b] = Byte.Parse(d.LinkKeyHex.AsSpan(b * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            }

            payload[off + 24] = 0; // pin_len
            off += 25;
        }

        _ = SendMgmtCommand(MgmtOpLoadLinkKeys, 0, payload);
    }

    private static Boolean SendMgmtBool(UInt16 opcode, UInt16 index, Boolean val) =>
        SendMgmtCommand(opcode, index, [val ? (Byte)1 : (Byte)0]);

    private static Boolean SendMgmtCommand(UInt16 opcode, UInt16 index, ReadOnlySpan<Byte> param)
    {
        Int32 fd = _mgmtFd;
        if (fd < 0) return false;

        Byte[] pkt = new Byte[6 + param.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(pkt.AsSpan(0, 2), opcode);
        BinaryPrimitives.WriteUInt16LittleEndian(pkt.AsSpan(2, 2), index);
        BinaryPrimitives.WriteUInt16LittleEndian(pkt.AsSpan(4, 2), (UInt16)param.Length);
        param.CopyTo(pkt.AsSpan(6));

        fixed (Byte* pPkt = pkt)
        {
            return NativeLinuxInterop.Write(fd, pPkt, (UIntPtr)pkt.Length) == (IntPtr)pkt.Length;
        }
    }

    private static void MgmtEventLoop()
    {
        Byte[] buf = new Byte[1024];
        while (_mgmtRunning && _mgmtFd >= 0)
        {
            try
            {
                NativeLinuxInterop.PollFd pfd = new() { Fd = _mgmtFd, Events = NativeLinuxInterop.POLLIN };
                Int32 prc = NativeLinuxInterop.Poll(&pfd, 1, 500);
                if (prc <= 0) continue;

                fixed (Byte* pBuf = buf)
                {
                    IntPtr got = NativeLinuxInterop.Read(_mgmtFd, pBuf, (UIntPtr)buf.Length);
                    Int32 n = (Int32)got;
                    if (n < 6)
                    {
                        if (got <= 0) break;
                        continue;
                    }

                    UInt16 evCode = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(0, 2));
                    UInt16 paramLen = BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(4, 2));
                    if (n < 6 + paramLen) continue;
                    HandleMgmtEvent(evCode, buf.AsSpan(6, paramLen));
                }
            }
            catch
            {
                break;
            }
        }
    }

    private static void HandleMgmtEvent(UInt16 evCode, ReadOnlySpan<Byte> p)
    {
        switch (evCode)
        {
            case MgmtEvDeviceFound:
                if (p.Length >= 14)
                {
                    String addr = FormatBdAddr(p.Slice(0, 6));
                    Byte addrType = p[6];
                    SByte rssi = unchecked((SByte)p[7]);
                    UInt16 eirLen = BinaryPrimitives.ReadUInt16LittleEndian(p.Slice(12, 2));
                    ReadOnlySpan<Byte> eir = p.Slice(14, Math.Min((Int32)eirLen, p.Length - 14));
                    ParseEirAndAdData(eir, out String name, out UInt32 cod, out Boolean hasAudioUuid);
                    lock (Sync)
                    {
                        if (!Devices.TryGetValue(addr, out TrackedDevice? td))
                        {
                            td = new TrackedDevice { Address = addr };
                            Devices[addr] = td;
                        }

                        td.AddressType = addrType;
                        td.Rssi = rssi;
                        if (cod != 0) td.ClassOfDevice = cod;
                        if (hasAudioUuid) td.HasAudioSinkUuid = true;
                        if (!String.IsNullOrWhiteSpace(name)) td.Name = name;
                    }
                }

                break;

            case MgmtEvDeviceConnected:
                if (p.Length >= 13)
                {
                    String addr = FormatBdAddr(p.Slice(0, 6));
                    UInt16 eirLen = BinaryPrimitives.ReadUInt16LittleEndian(p.Slice(11, 2));
                    ReadOnlySpan<Byte> eir = p.Slice(13, Math.Min((Int32)eirLen, p.Length - 13));
                    ParseEirAndAdData(eir, out String name, out UInt32 cod, out Boolean hasAudioUuid);
                    lock (Sync)
                    {
                        if (Devices.TryGetValue(addr, out TrackedDevice? td))
                        {
                            if (cod != 0) td.ClassOfDevice = cod;
                            if (hasAudioUuid) td.HasAudioSinkUuid = true;
                            if (!String.IsNullOrWhiteSpace(name)) td.Name = name;
                        }
                    }
                }

                break;

            case MgmtEvDeviceDisconnected:
                if (p.Length >= 7)
                {
                    String addr = FormatBdAddr(p.Slice(0, 6));
                    if (String.Equals(LumosBluetoothA2dpStreamer.ConnectedAddress, addr, StringComparison.OrdinalIgnoreCase))
                    {
                        LumosBluetoothA2dpStreamer.DisconnectActive();
                        lock (Sync)
                        {
                            if (Devices.TryGetValue(addr, out TrackedDevice? td))
                            {
                                td.IsConnected = false;
                                td.IsConnecting = false;
                            }
                        }

                        AudioConnectionChanged?.Invoke(null, null);
                    }
                }

                break;

            case MgmtEvUserConfirmRequest:
                if (p.Length >= 7)
                {
                    Byte[] reply = p.Slice(0, 7).ToArray();
                    _ = SendMgmtCommand(MgmtOpUserConfirmReply, 0, reply);
                }

                break;

            case MgmtEvPinCodeRequest:
                if (p.Length >= 7)
                {
                    Byte[] reply = new Byte[24];
                    p.Slice(0, 7).CopyTo(reply);
                    reply[7] = 4;
                    reply[8] = (Byte)'0';
                    reply[9] = (Byte)'0';
                    reply[10] = (Byte)'0';
                    reply[11] = (Byte)'0';
                    _ = SendMgmtCommand(MgmtOpPinCodeReply, 0, reply);
                }

                break;

            case MgmtEvNewLinkKey:
                if (p.Length >= 26)
                {
                    String addr = FormatBdAddr(p.Slice(1, 6));
                    Byte addrType = p[7];
                    Byte keyType = p[8];
                    StringBuilder hex = new(32);
                    for (Int32 i = 0; i < 16; i++)
                    {
                        hex.Append(p[9 + i].ToString("X2", CultureInfo.InvariantCulture));
                    }

                    lock (Sync)
                    {
                        if (!Devices.TryGetValue(addr, out TrackedDevice? td))
                        {
                            td = new TrackedDevice { Address = addr };
                            Devices[addr] = td;
                        }

                        td.AddressType = addrType;
                        td.IsPaired = true;
                        td.LinkKeyType = keyType;
                        td.LinkKeyHex = hex.ToString();
                        SaveStoreLocked();
                    }
                }

                break;

            case MgmtEvDiscovering:
                if (p.Length >= 2)
                {
                    lock (Sync)
                    {
                        _mgmtDiscovering = p[1] != 0;
                    }
                }

                break;

            case MgmtEvCmdComplete:
            case MgmtEvCmdStatus:
                if (p.Length >= 3)
                {
                    UInt16 op = BinaryPrimitives.ReadUInt16LittleEndian(p.Slice(0, 2));
                    Byte status = p[2];
                    if (op == MgmtOpPairDevice)
                    {
                        lock (Sync)
                        {
                            _lastPairStatus = status;
                            _pairWait?.Set();
                        }
                    }
                }

                break;

            case MgmtEvAuthFailed:
                if (p.Length >= 8)
                {
                    lock (Sync)
                    {
                        _lastPairStatus = p[7];
                        _pairWait?.Set();
                    }
                }

                break;
        }
    }

    private static List<BluetoothDiscoveredDevice> BuildSortedDeviceList()
    {
        lock (Sync)
        {
            List<TrackedDevice> all = [.. Devices.Values];
            all.Sort((a, b) =>
            {
                Int32 c = b.IsConnected.CompareTo(a.IsConnected);
                if (c != 0) return c;
                c = b.IsConnecting.CompareTo(a.IsConnecting);
                if (c != 0) return c;
                c = b.IsPaired.CompareTo(a.IsPaired);
                if (c != 0) return c;
                c = (!String.IsNullOrWhiteSpace(b.Name)).CompareTo(!String.IsNullOrWhiteSpace(a.Name));
                if (c != 0) return c;
                c = b.IsAudioSink.CompareTo(a.IsAudioSink);
                if (c != 0) return c;
                c = b.Rssi.CompareTo(a.Rssi);
                if (c != 0) return c;
                return StringComparer.Ordinal.Compare(a.Address, b.Address);
            });

            List<BluetoothDiscoveredDevice> res = new(all.Count);
            for (Int32 i = 0; i < all.Count; i++)
            {
                TrackedDevice d = all[i];
                res.Add(new BluetoothDiscoveredDevice(
                    Address: d.Address,
                    DeviceClassLabel: DescribeDeviceClass(d.ClassOfDevice),
                    ClassOfDevice: d.ClassOfDevice,
                    Name: d.Name,
                    IsPaired: d.IsPaired,
                    IsConnected: d.IsConnected,
                    IsConnecting: d.IsConnecting,
                    IsAudioSink: d.IsAudioSink,
                    Rssi: d.Rssi,
                    AddressType: d.AddressType));
            }

            return res;
        }
    }

    private static void EnsureStoreLoadedLocked()
    {
        if (_storeLoaded) return;
        _storeLoaded = true;
        if (!OperatingSystem.IsLinux()) return;

        try
        {
            if (!File.Exists(DevicesStorePath)) return;
            List<StoredBluetoothDevice> list = ParseStoredDevices(File.ReadAllText(DevicesStorePath, Encoding.UTF8));
            for (Int32 i = 0; i < list.Count; i++)
            {
                StoredBluetoothDevice s = list[i];
                Devices[s.Address] = new TrackedDevice
                {
                    Address = s.Address,
                    Name = s.Name,
                    ClassOfDevice = s.ClassOfDevice,
                    AddressType = s.AddressType,
                    IsPaired = s.IsPaired,
                    LinkKeyType = s.LinkKeyType,
                    LinkKeyHex = s.LinkKeyHex
                };
            }
        }
        catch { }
    }

    private static void SaveStoreLocked()
    {
        if (!OperatingSystem.IsLinux()) return;
        try
        {
            Directory.CreateDirectory("/data/lumos");
            List<StoredBluetoothDevice> persist = [];
            foreach (TrackedDevice d in Devices.Values)
            {
                if (d.IsPaired || !String.IsNullOrWhiteSpace(d.Name))
                {
                    persist.Add(new StoredBluetoothDevice(
                        d.Address, d.Name, d.ClassOfDevice, d.AddressType, d.IsPaired, d.LinkKeyType, d.LinkKeyHex));
                }
            }

            String tmp = DevicesStorePath + ".tmp";
            File.WriteAllText(tmp, SerializeStoredDevices(persist), Encoding.UTF8);
            File.Move(tmp, DevicesStorePath, overwrite: true);
        }
        catch { }
    }

    private static String DecodeUtf8TrimNull(ReadOnlySpan<Byte> bytes)
    {
        Int32 end = bytes.IndexOf((Byte)0);
        if (end >= 0) bytes = bytes[..end];
        return Encoding.UTF8.GetString(bytes).Trim();
    }

    private static String? FindBluetoothRfkillPath()
    {
        try
        {
            if (Directory.Exists("/sys/class/bluetooth/hci0"))
            {
                String[] sub = Directory.GetDirectories("/sys/class/bluetooth/hci0", "rfkill*");
                if (sub.Length > 0) return sub[0];
            }

            if (Directory.Exists("/sys/class/rfkill"))
            {
                String[] rfDirs = Directory.GetDirectories("/sys/class/rfkill", "rfkill*");
                for (Int32 i = 0; i < rfDirs.Length; i++)
                {
                    String typePath = Path.Combine(rfDirs[i], "type");
                    if (File.Exists(typePath) &&
                        String.Equals(File.ReadAllText(typePath).Trim(), "bluetooth", StringComparison.OrdinalIgnoreCase))
                    {
                        return rfDirs[i];
                    }
                }
            }
        }
        catch { }

        return null;
    }

    private static Boolean ReadRfkillUnblocked(String? rfkillPath)
    {
        if (String.IsNullOrEmpty(rfkillPath)) return true;

        try
        {
            String softPath = Path.Combine(rfkillPath, "soft");
            if (File.Exists(softPath)) return File.ReadAllText(softPath).Trim() == "0";

            String statePath = Path.Combine(rfkillPath, "state");
            if (File.Exists(statePath)) return File.ReadAllText(statePath).Trim() == "1";
        }
        catch { }

        return true;
    }

    private static String ReadDeviceTreeBdAddress()
    {
        try
        {
            const String dtPath = "/proc/device-tree/soc/remoteproc@fb204000/smd-edge/wcnss/bluetooth/local-bd-address";
            if (File.Exists(dtPath))
            {
                Byte[] raw = File.ReadAllBytes(dtPath);
                if (raw.Length == 6)
                {
                    return $"{raw[5]:X2}:{raw[4]:X2}:{raw[3]:X2}:{raw[2]:X2}:{raw[1]:X2}:{raw[0]:X2}";
                }
            }
        }
        catch { }

        return "01:00:94:20:15:02";
    }

    private static String FormatBdAddr(Byte* b) =>
        String.Create(CultureInfo.InvariantCulture, $"{b[5]:X2}:{b[4]:X2}:{b[3]:X2}:{b[2]:X2}:{b[1]:X2}:{b[0]:X2}");

    private static String FormatBdAddr(ReadOnlySpan<Byte> b) =>
        String.Create(CultureInfo.InvariantCulture, $"{b[5]:X2}:{b[4]:X2}:{b[3]:X2}:{b[2]:X2}:{b[1]:X2}:{b[0]:X2}");

    private static void TryWriteText(String path, String content)
    {
        try { File.WriteAllText(path, content, Encoding.ASCII); } catch { }
    }
}
