using System.Net;
using System.Net.Sockets;
using System.Text;
using LUMOS.Sdk;

namespace LUMOS.Ldb;

/// <summary>
/// Reusable LUMOS Debug Bridge (LDB) client library — shared by the `ldb` CLI and future GUI frontends.
/// </summary>
public static class LdbClient
{
    public static readonly String[] DefaultDeviceHosts = ["169.254.42.1", "172.16.42.1"];
    public const Int32 DeviceControlPort = 2324;

    public static String SendDeviceCommand(String command)
    {
        for (Int32 i = 0; i < DefaultDeviceHosts.Length; i++)
        {
            String host = DefaultDeviceHosts[i];
            try
            {
                using TcpClient tcp = new();
                IAsyncResult ar = tcp.BeginConnect(host, DeviceControlPort, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(TimeSpan.FromMilliseconds(800)) || !tcp.Connected)
                {
                    continue;
                }

                tcp.EndConnect(ar);
                using NetworkStream net = tcp.GetStream();
                net.ReadTimeout = 10000;
                net.WriteTimeout = 3000;
                Byte[] req = Encoding.UTF8.GetBytes(command + "\n");
                net.Write(req, 0, req.Length);
                net.Flush();

                using MemoryStream ms = new();
                Byte[] buf = new Byte[8192];
                while (true)
                {
                    Int32 n = net.Read(buf, 0, buf.Length);
                    if (n <= 0) break;
                    ms.Write(buf, 0, n);
                }

                return Encoding.UTF8.GetString(ms.ToArray()).Trim();
            }
            catch { }
        }

        throw new InvalidOperationException("No LUMOS device detected over USB (169.254.42.1:2324).");
    }
}

internal static class Program
{
    private static Int32 Main(String[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintUsage();
            return 0;
        }

        String cmd = args[0].Trim().ToLowerInvariant();
        try
        {
            return cmd switch
            {
                "keygen" => CmdKeygen(args),
                "pack" => CmdPack(args),
                "verify" => CmdVerify(args),
                "status" or "devices" => CmdStatus(),
                "apps" or "list" => CmdListApps(),
                "install" => CmdInstall(args),
                "uninstall" or "remove" => CmdUninstall(args),
                "launch" or "open" => CmdLaunch(args),
                _ => UnknownCommand(cmd)
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }

    private static void PrintUsage()
    {
        Console.WriteLine("""
            LUMOS Debug Bridge (ldb) — App/design packager, signer, and USB device manager

            Packaging & Signing:
              ldb keygen <out-dir> <key-id>
              ldb pack   <source-dir> <out.lumos> [--key <private.pem>] [--key-id <id>]
              ldb verify <file.lumos> [--keys <public-keys-dir>]

            USB Device Management (requires device unlocked):
              ldb devices | status
              ldb apps
              ldb install   <file.lumos>
              ldb uninstall <app-or-pack-id>
              ldb launch    <app-id>   (alias: open)
            """);
    }

    private static Int32 UnknownCommand(String cmd)
    {
        Console.Error.WriteLine($"Unknown command '{cmd}'. Run 'ldb --help' for usage.");
        return 2;
    }

    private static Int32 CmdKeygen(String[] args)
    {
        if (args.Length < 3)
        {
            Console.Error.WriteLine("Usage: ldb keygen <out-dir> <key-id>");
            return 2;
        }

        (String privPath, String pubPath) = LumosKeyring.GenerateAndSaveKeyPair(args[1], args[2]);
        Console.WriteLine("Generated ECDSA P-256 publisher keypair:");
        Console.WriteLine($"  Private (KEEP SECRET): {privPath}");
        Console.WriteLine($"  Public  (PUBLISH):     {pubPath}");
        return 0;
    }

    private static Int32 CmdPack(String[] args)
    {
        if (args.Length < 3)
        {
            Console.Error.WriteLine("Usage: ldb pack <source-dir> <out.lumos> [--key <private.pem>] [--key-id <id>]");
            return 2;
        }

        String srcDir = args[1];
        String outFile = args[2];
        String? privKeyPath = null;
        String? keyId = null;
        for (Int32 i = 3; i < args.Length - 1; i++)
        {
            if (args[i] == "--key") privKeyPath = args[++i];
            else if (args[i] == "--key-id") keyId = args[++i];
        }

        String? privPem = !String.IsNullOrEmpty(privKeyPath) ? File.ReadAllText(privKeyPath, Encoding.UTF8) : null;
        if (!String.IsNullOrEmpty(privKeyPath) && String.IsNullOrEmpty(keyId))
        {
            String fn = Path.GetFileName(privKeyPath);
            keyId = fn.EndsWith(".private.pem", StringComparison.OrdinalIgnoreCase)
                ? fn[..^".private.pem".Length]
                : Path.GetFileNameWithoutExtension(fn);
        }

        LumosPackageInstaller.PackDirectory(srcDir, outFile, privPem, keyId);
        String sha = LumosPackageInstaller.ComputeFileSha256Hex(outFile);
        Int64 sz = new FileInfo(outFile).Length;
        Console.WriteLine($"Packed {outFile} ({sz} B, sha256={sha}, signed={(privPem is not null ? $"yes ({keyId})" : "no")})");
        return 0;
    }

    private static Int32 CmdVerify(String[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("Usage: ldb verify <file.lumos> [--keys <dir>]");
            return 2;
        }

        String? keysDir = null;
        for (Int32 i = 2; i < args.Length - 1; i++)
        {
            if (args[i] == "--keys") keysDir = args[++i];
        }

        LumosPackageVerification v = LumosPackageInstaller.VerifyPackage(args[1], keysDir);
        Console.WriteLine($"Structure : {(v.IsValidStructure ? "OK" : "INVALID")}");
        Console.WriteLine($"Integrity : {(v.IsIntegrityValid ? "OK" : "FAILED")}");
        Console.WriteLine($"Signature : {(v.IsSignatureValid ? $"VALID ({v.PublisherKeyId})" : (String.IsNullOrEmpty(v.PublisherKeyId) ? "UNSIGNED" : $"UNVERIFIED ({v.PublisherKeyId})"))}");
        Console.WriteLine($"Trusted   : {(v.IsTrustedPublisher ? "YES" : "NO")}");
        if (v.Manifest is not null)
        {
            Console.WriteLine($"Package   : {v.Manifest.Name} ({v.Manifest.Id}) v{v.Manifest.Version} [{v.Manifest.Kind}] by {v.Manifest.Publisher}");
            Console.WriteLine($"Files     : {v.Manifest.Files.Count}");
        }

        if (!String.IsNullOrEmpty(v.Error)) Console.Error.WriteLine($"Error     : {v.Error}");
        return v.IsValidStructure && v.IsIntegrityValid ? 0 : 1;
    }

    private static Int32 CmdStatus()
    {
        String resp = LdbClient.SendDeviceCommand("status");
        Console.WriteLine(resp);
        return resp.StartsWith("LOCKED:", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
    }

    private static Int32 CmdListApps()
    {
        String resp = LdbClient.SendDeviceCommand("sh /opt/lumos/bin/lumos-shell --list-apps");
        Console.WriteLine(resp);
        return 0;
    }

    private static Int32 CmdLaunch(String[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("Usage: ldb launch <app-id>");
            return 2;
        }

        String id = args[1].Trim().ToLowerInvariant();
        String resp = LdbClient.SendDeviceCommand($"ui launch {id}");
        Console.WriteLine(resp);
        return 0;
    }

    private static Int32 CmdUninstall(String[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("Usage: ldb uninstall <app-or-pack-id>");
            return 2;
        }

        String id = args[1].Trim().ToLowerInvariant();
        String resp = LdbClient.SendDeviceCommand($"sh /opt/lumos/bin/lumos-shell --uninstall {id}");
        Console.WriteLine(resp);
        return resp.Contains("OK:", StringComparison.Ordinal) ? 0 : 1;
    }

    private static Int32 CmdInstall(String[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("Usage: ldb install <file.lumos>");
            return 2;
        }

        String localPath = Path.GetFullPath(args[1]);
        if (!File.Exists(localPath))
        {
            Console.Error.WriteLine($"File not found: {localPath}");
            return 1;
        }

        LumosPackageVerification localCheck = LumosPackageInstaller.VerifyPackage(localPath);
        if (!localCheck.IsValidStructure || !localCheck.IsIntegrityValid || localCheck.Manifest is null)
        {
            Console.Error.WriteLine($"Package check failed: {localCheck.Error}");
            return 1;
        }

        // Discover host USB NCM IP as seen by the connected LUMOS device
        String neigh = LdbClient.SendDeviceCommand("sh ip neigh show dev usb0");
        if (neigh.StartsWith("LOCKED:", StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine(neigh);
            return 1;
        }

        String? hostIp = null;
        foreach (String line in neigh.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            String[] toks = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (toks.Length >= 1 && IPAddress.TryParse(toks[0], out _))
            {
                hostIp = toks[0];
                break;
            }
        }

        if (String.IsNullOrEmpty(hostIp))
        {
            Console.Error.WriteLine("Unable to determine USB NCM host IP from device.");
            return 1;
        }

        Byte[] pkgBytes = File.ReadAllBytes(localPath);
        String remoteTmp = $"/tmp/{localCheck.Manifest.Id}.lumos";
        Int32 port = 18980 + (Environment.ProcessId % 500);

        using TcpListener listener = new(IPAddress.Parse(hostIp), port);
        listener.Start();
        Task<TcpClient> acceptTask = listener.AcceptTcpClientAsync();

        _ = LdbClient.SendDeviceCommand($"sh rm -f {remoteTmp} /tmp/lumos-usb-inst.done; (wget -q -O {remoteTmp} http://{hostIp}:{port}/pkg.lumos && /opt/lumos/bin/lumos-shell --install {remoteTmp} --source usb > /tmp/lumos-usb-inst.done 2>&1; rm -f {remoteTmp}) &");

        if (!acceptTask.Wait(TimeSpan.FromSeconds(12)))
        {
            Console.Error.WriteLine("Timed out waiting for device to fetch package over USB.");
            return 1;
        }

        using (TcpClient client = acceptTask.Result)
        using (NetworkStream stream = client.GetStream())
        {
            Byte[] req = new Byte[2048];
            _ = stream.Read(req, 0, req.Length);
            Byte[] hdr = Encoding.ASCII.GetBytes($"HTTP/1.0 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Length: {pkgBytes.Length}\r\nConnection: close\r\n\r\n");
            stream.Write(hdr, 0, hdr.Length);
            stream.Write(pkgBytes, 0, pkgBytes.Length);
            stream.Flush();
        }

        for (Int32 attempt = 0; attempt < 20; attempt++)
        {
            Thread.Sleep(250);
            String res = LdbClient.SendDeviceCommand("sh cat /tmp/lumos-usb-inst.done 2>/dev/null").Trim();
            if (!String.IsNullOrEmpty(res))
            {
                Console.WriteLine(res);
                return res.StartsWith("OK:", StringComparison.Ordinal) ? 0 : 1;
            }
        }

        Console.Error.WriteLine("Timed out waiting for installation result.");
        return 1;
    }
}
