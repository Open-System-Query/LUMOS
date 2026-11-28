using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LUMOS.UI;

namespace LUMOS.Sdk;

public sealed record LumosPackageManifest(
    String Id,
    String Name,
    String Kind,
    String Version,
    String Publisher,
    String PublisherKeyId,
    String Description,
    String Category,
    String Entry,
    String Icon,
    String ExecCommand,
    String BrandHex,
    String GlyphHex,
    IReadOnlyList<String> Permissions,
    IReadOnlyDictionary<String, String> Files);

public sealed record LumosPackageSignature(
    String Algorithm,
    String KeyId,
    String SignatureBase64,
    String SignedAtUtc);

public sealed record LumosPackageVerification(
    Boolean IsValidStructure,
    Boolean IsIntegrityValid,
    Boolean IsSignatureValid,
    Boolean IsTrustedPublisher,
    String PublisherKeyId,
    String Error,
    LumosPackageManifest? Manifest);

public sealed record LumosInstallResult(
    Boolean Success,
    Boolean SideloadBlocked,
    String SourceId,
    String AppId,
    String Name,
    String Kind,
    Boolean VerifiedPublisher,
    String Message);

/// <summary>
/// Per-source sideloading permissions ("Settings -> Apps -> Install unknown apps"),
/// matching modern mobile OS per-source trust (Browser, Files, USB CLI).
/// Verified Marketplace packages signed by a trusted publisher key always install without toggling sideloading.
/// </summary>
public static class LumosSideloadPolicyStore
{
    private const String StorePath = "/data/lumos/sideload_sources.cfg";

    public static readonly (String Id, String Name, String Description, Boolean DefaultAllowed)[] Sources =
    [
        ("browser", "Browser", "Allow installing downloaded .lumos packages from Browser", false),
        ("files", "Files", "Allow installing local .lumos packages opened in Files", false),
        ("usb", "LDB (USB Debug Bridge)", "Allow installing unsigned .lumos packages over USB via LDB", true)
    ];

    public static Boolean IsSourceAllowed(String sourceId)
    {
        String norm = (sourceId ?? String.Empty).Trim().ToLowerInvariant();
        if (norm == "marketplace") return false; // Marketplace enforces signature verification unless user sideloads explicitly

        Dictionary<String, Boolean> map = LoadMap();
        if (map.TryGetValue(norm, out Boolean allowed))
        {
            return allowed;
        }

        for (Int32 i = 0; i < Sources.Length; i++)
        {
            if (Sources[i].Id == norm) return Sources[i].DefaultAllowed;
        }

        return false;
    }

    public static void SetSourceAllowed(String sourceId, Boolean allowed)
    {
        String norm = (sourceId ?? String.Empty).Trim().ToLowerInvariant();
        if (String.IsNullOrEmpty(norm)) return;
        try
        {
            Dictionary<String, Boolean> map = LoadMap();
            map[norm] = allowed;
            Directory.CreateDirectory("/data/lumos");
            StringBuilder sb = new();
            foreach (KeyValuePair<String, Boolean> kv in map)
            {
                sb.Append(kv.Key).Append('=').Append(kv.Value ? "1" : "0").Append('\n');
            }

            File.WriteAllText(StorePath, sb.ToString(), new UTF8Encoding(false));
        }
        catch { }
    }

    private static Dictionary<String, Boolean> LoadMap()
    {
        Dictionary<String, Boolean> map = new(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(StorePath))
            {
                foreach (String raw in File.ReadAllLines(StorePath, Encoding.UTF8))
                {
                    String line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith('#')) continue;
                    Int32 eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    String k = line[..eq].Trim().ToLowerInvariant();
                    String v = line[(eq + 1)..].Trim();
                    map[k] = v is "1" or "true" or "yes" or "on";
                }
            }
        }
        catch { }

        return map;
    }
}

/// <summary>
/// ECDSA P-256 (SHA-256, RFC 3279 DER) cryptographic keyring for LUMOS packages.
/// 100% natively interoperable with PHP openssl_sign / openssl_verify and .NET 11 NativeAOT.
/// </summary>
public static class LumosKeyring
{
    public const String SystemKeysDir = "/opt/lumos/keys";
    public const String UserKeysDir = "/data/lumos/keys";

    public static (String PrivatePem, String PublicPem) GenerateKeyPair()
    {
        using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        String privPem = ecdsa.ExportPkcs8PrivateKeyPem();
        String pubPem = ecdsa.ExportSubjectPublicKeyInfoPem();
        return (privPem, pubPem);
    }

    public static (String PrivatePath, String PublicPath) GenerateAndSaveKeyPair(String outDir, String keyId)
    {
        Directory.CreateDirectory(outDir);
        (String privPem, String pubPem) = GenerateKeyPair();
        String safeId = SanitizeKeyId(keyId);
        String privPath = Path.Combine(outDir, $"{safeId}.private.pem");
        String pubPath = Path.Combine(outDir, $"{safeId}.public.pem");
        File.WriteAllText(privPath, privPem + "\n", new UTF8Encoding(false));
        File.WriteAllText(pubPath, pubPem + "\n", new UTF8Encoding(false));
        return (privPath, pubPath);
    }

    public static String SignBytes(Byte[] payload, String privateKeyPem)
    {
        using ECDsa ecdsa = ECDsa.Create();
        ecdsa.ImportFromPem(privateKeyPem);
        Byte[] sig = ecdsa.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        return Convert.ToBase64String(sig);
    }

    public static Boolean VerifyBytes(Byte[] payload, String signatureBase64, String publicKeyPem)
    {
        try
        {
            Byte[] sig = Convert.FromBase64String(signatureBase64.Trim());
            using ECDsa ecdsa = ECDsa.Create();
            ecdsa.ImportFromPem(publicKeyPem);
            return ecdsa.VerifyData(payload, sig, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
        catch
        {
            return false;
        }
    }

    public static Dictionary<String, String> LoadTrustedPublicKeys(String? extraDir = null)
    {
        Dictionary<String, String> keys = new(StringComparer.OrdinalIgnoreCase);
        String[] dirs = String.IsNullOrEmpty(extraDir)
            ? [SystemKeysDir, UserKeysDir]
            : [SystemKeysDir, UserKeysDir, extraDir];

        for (Int32 d = 0; d < dirs.Length; d++)
        {
            if (!Directory.Exists(dirs[d])) continue;
            try
            {
                foreach (String f in Directory.GetFiles(dirs[d], "*.pem"))
                {
                    String fn = Path.GetFileName(f);
                    if (fn.Contains("private", StringComparison.OrdinalIgnoreCase)) continue;
                    String id = fn.EndsWith(".public.pem", StringComparison.OrdinalIgnoreCase)
                        ? fn[..^".public.pem".Length]
                        : Path.GetFileNameWithoutExtension(fn);
                    String pem = File.ReadAllText(f, Encoding.UTF8);
                    if (pem.Contains("BEGIN PUBLIC KEY", StringComparison.Ordinal))
                    {
                        keys[id] = pem;
                    }
                }
            }
            catch { }
        }

        return keys;
    }

    public static String SanitizeKeyId(String keyId)
    {
        StringBuilder sb = new();
        foreach (Char ch in (keyId ?? String.Empty).Trim().ToLowerInvariant())
        {
            if (Char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.') sb.Append(ch);
        }

        return sb.Length > 0 ? sb.ToString() : "lumos-publisher";
    }
}

/// <summary>
/// Universal .lumos signed package packager, verifier, and installer for BOTH standalone apps
/// and modular LUMUI design packs (zero hardcoded OS logic).
/// </summary>
public static class LumosPackageInstaller
{
    public const String AppsDir = "/data/lumos/apps";
    public const String PacksDir = "/data/lumos/packs";
    public const String PresentationsDir = "/data/lumos/presentations";
    public const String Extension = ".lumos";

    public static String ComputeSha256Hex(Byte[] data) =>
        Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    public static String ComputeFileSha256Hex(String filePath)
    {
        using FileStream fs = File.OpenRead(filePath);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }

    /// <summary>
    /// Packs a directory containing manifest.json (and payload files such as pack.json or app binaries/assets)
    /// into a deterministic, optionally ECDSA-P256 signed .lumos ZIP package.
    /// </summary>
    public static void PackDirectory(
        String sourceDir,
        String outputLumosPath,
        String? privateKeyPem = null,
        String? keyId = null)
    {
        String manifestPath = Path.Combine(sourceDir, "manifest.json");
        if (!File.Exists(manifestPath))
        {
            throw new FileNotFoundException("Package directory must contain manifest.json.", manifestPath);
        }

        LumosPackageManifest parsed = ParseManifestJson(File.ReadAllText(manifestPath, Encoding.UTF8))
            ?? throw new InvalidDataException("Invalid manifest.json in package directory.");

        // Collect all payload files (everything except manifest.json & signature.json)
        SortedDictionary<String, String> hashes = new(StringComparer.Ordinal);
        List<(String RelPath, String FullPath)> payloadFiles = [];
        foreach (String full in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            String rel = Path.GetRelativePath(sourceDir, full).Replace('\\', '/');
            if (rel.Equals("manifest.json", StringComparison.OrdinalIgnoreCase) ||
                rel.Equals("signature.json", StringComparison.OrdinalIgnoreCase) ||
                rel.StartsWith(".git/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            hashes[rel] = ComputeFileSha256Hex(full);
            payloadFiles.Add((rel, full));
        }

        payloadFiles.Sort((a, b) => StringComparer.Ordinal.Compare(a.RelPath, b.RelPath));
        String effectiveKeyId = !String.IsNullOrWhiteSpace(keyId) ? LumosKeyring.SanitizeKeyId(keyId) : parsed.PublisherKeyId;
        LumosPackageManifest canonicalManifest = parsed with
        {
            PublisherKeyId = effectiveKeyId,
            Files = hashes
        };

        String canonicalJson = SerializeManifestJson(canonicalManifest);
        Byte[] canonicalBytes = Encoding.UTF8.GetBytes(canonicalJson);

        String? outDir = Path.GetDirectoryName(outputLumosPath);
        if (!String.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);
        if (File.Exists(outputLumosPath)) File.Delete(outputLumosPath);

        using FileStream fs = File.Create(outputLumosPath);
        using ZipArchive zip = new(fs, ZipArchiveMode.Create);

        WriteZipBytes(zip, "manifest.json", canonicalBytes);

        if (!String.IsNullOrWhiteSpace(privateKeyPem))
        {
            String sigB64 = LumosKeyring.SignBytes(canonicalBytes, privateKeyPem);
            String sigJson = SerializeSignatureJson(new LumosPackageSignature(
                Algorithm: "ECDSA-P256-SHA256",
                KeyId: effectiveKeyId,
                SignatureBase64: sigB64,
                SignedAtUtc: DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture)));
            WriteZipBytes(zip, "signature.json", Encoding.UTF8.GetBytes(sigJson));
        }

        for (Int32 i = 0; i < payloadFiles.Count; i++)
        {
            WriteZipBytes(zip, payloadFiles[i].RelPath, File.ReadAllBytes(payloadFiles[i].FullPath));
        }
    }

    public static LumosPackageVerification VerifyPackage(String lumosPath, String? extraPublicKeyDir = null)
    {
        if (!File.Exists(lumosPath))
        {
            return new LumosPackageVerification(false, false, false, false, String.Empty, "Package file not found.", null);
        }

        try
        {
            using FileStream fs = File.OpenRead(lumosPath);
            using ZipArchive zip = new(fs, ZipArchiveMode.Read);

            ZipArchiveEntry? manEntry = zip.GetEntry("manifest.json");
            if (manEntry is null)
            {
                return new LumosPackageVerification(false, false, false, false, String.Empty, "Missing manifest.json.", null);
            }

            Byte[] manifestBytes = ReadZipBytes(manEntry);
            LumosPackageManifest? manifest = ParseManifestJson(Encoding.UTF8.GetString(manifestBytes));
            if (manifest is null || String.IsNullOrWhiteSpace(manifest.Id) || String.IsNullOrWhiteSpace(manifest.Name))
            {
                return new LumosPackageVerification(false, false, false, false, String.Empty, "Invalid manifest.json metadata.", null);
            }

            // Prevent path traversal and verify every declared payload hash
            foreach (ZipArchiveEntry entry in zip.Entries)
            {
                String norm = entry.FullName.Replace('\\', '/');
                if (norm.StartsWith('/') || norm.Contains("..", StringComparison.Ordinal))
                {
                    return new LumosPackageVerification(false, false, false, false, manifest.PublisherKeyId, "Unsafe archive path detected.", manifest);
                }
            }

            foreach (KeyValuePair<String, String> kv in manifest.Files)
            {
                ZipArchiveEntry? pe = zip.GetEntry(kv.Key);
                if (pe is null)
                {
                    return new LumosPackageVerification(true, false, false, false, manifest.PublisherKeyId, $"Missing payload file '{kv.Key}'.", manifest);
                }

                String actualHash = ComputeSha256Hex(ReadZipBytes(pe));
                if (!actualHash.Equals(kv.Value, StringComparison.OrdinalIgnoreCase))
                {
                    return new LumosPackageVerification(true, false, false, false, manifest.PublisherKeyId, $"Checksum mismatch on '{kv.Key}'.", manifest);
                }
            }

            // Optional cryptographic signature verification against trusted publisher keyring
            ZipArchiveEntry? sigEntry = zip.GetEntry("signature.json");
            if (sigEntry is null)
            {
                return new LumosPackageVerification(true, true, false, false, manifest.PublisherKeyId, String.Empty, manifest);
            }

            LumosPackageSignature? sig = ParseSignatureJson(Encoding.UTF8.GetString(ReadZipBytes(sigEntry)));
            if (sig is null || String.IsNullOrWhiteSpace(sig.SignatureBase64))
            {
                return new LumosPackageVerification(true, true, false, false, manifest.PublisherKeyId, "Malformed signature.json.", manifest);
            }

            Dictionary<String, String> trusted = LumosKeyring.LoadTrustedPublicKeys(extraPublicKeyDir);
            if (!trusted.TryGetValue(sig.KeyId, out String? pubPem))
            {
                return new LumosPackageVerification(true, true, false, false, sig.KeyId, String.Empty, manifest);
            }

            Boolean sigOk = LumosKeyring.VerifyBytes(manifestBytes, sig.SignatureBase64, pubPem);
            return new LumosPackageVerification(
                IsValidStructure: true,
                IsIntegrityValid: true,
                IsSignatureValid: sigOk,
                IsTrustedPublisher: sigOk,
                PublisherKeyId: sig.KeyId,
                Error: sigOk ? String.Empty : "Cryptographic signature verification failed.",
                Manifest: manifest);
        }
        catch (Exception ex)
        {
            return new LumosPackageVerification(false, false, false, false, String.Empty, $"Package error: {ex.Message}", null);
        }
    }

    public static LumosInstallResult InstallPackage(
        String lumosPath,
        String sourceId,
        String? extraPublicKeyDir = null,
        Boolean allowUntrustedOverride = false)
    {
        LumosPackageVerification v = VerifyPackage(lumosPath, extraPublicKeyDir);
        if (!v.IsValidStructure || !v.IsIntegrityValid || v.Manifest is null)
        {
            return new LumosInstallResult(false, false, sourceId, String.Empty, String.Empty, String.Empty, false,
                String.IsNullOrEmpty(v.Error) ? "Invalid or corrupted .lumos package." : v.Error);
        }

        LumosPackageManifest m = v.Manifest;
        Boolean trustedVerified = v.IsTrustedPublisher && v.IsSignatureValid;
        if (!trustedVerified)
        {
            if (!allowUntrustedOverride && !LumosSideloadPolicyStore.IsSourceAllowed(sourceId))
            {
                return new LumosInstallResult(
                    Success: false,
                    SideloadBlocked: true,
                    SourceId: sourceId,
                    AppId: m.Id,
                    Name: m.Name,
                    Kind: m.Kind,
                    VerifiedPublisher: false,
                    Message: $"Installing unknown packages from {sourceId} is disabled. Enable it in Settings → Apps → Install unknown apps.");
            }
        }

        try
        {
            Boolean isDesignPack = m.Kind.Equals("design-pack", StringComparison.OrdinalIgnoreCase);
            String targetDir = Path.Combine(isDesignPack ? PacksDir : AppsDir, m.Id);
            if (Directory.Exists(targetDir))
            {
                Directory.Delete(targetDir, recursive: true);
            }

            Directory.CreateDirectory(targetDir);

            using FileStream fs = File.OpenRead(lumosPath);
            using ZipArchive zip = new(fs, ZipArchiveMode.Read);
            foreach (ZipArchiveEntry entry in zip.Entries)
            {
                if (String.IsNullOrEmpty(entry.Name)) continue;
                String rel = entry.FullName.Replace('\\', '/');
                if (rel.StartsWith('/') || rel.Contains("..", StringComparison.Ordinal)) continue;
                String dst = Path.Combine(targetDir, rel.Replace('/', Path.DirectorySeparatorChar));
                String? parent = Path.GetDirectoryName(dst);
                if (!String.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                entry.ExtractToFile(dst, overwrite: true);
            }

            if (isDesignPack)
            {
                String packJsonSrc = Path.Combine(targetDir, String.IsNullOrEmpty(m.Entry) ? "pack.json" : m.Entry);
                if (!File.Exists(packJsonSrc))
                {
                    packJsonSrc = Path.Combine(targetDir, "payload", "pack.json");
                }

                if (File.Exists(packJsonSrc))
                {
                    Directory.CreateDirectory(PresentationsDir);
                    File.Copy(packJsonSrc, Path.Combine(PresentationsDir, $"{m.Id}.json"), overwrite: true);
                    LumosPresentationRegistry.ReloadExternalPacks();
                }

                // Copy any bundled wallpapers into /data/lumos/Wallpapers so Photos & Personalization show them immediately
                String wallSrc = Path.Combine(targetDir, "wallpapers");
                if (Directory.Exists(wallSrc))
                {
                    String wallDst = "/data/lumos/Wallpapers";
                    Directory.CreateDirectory(wallDst);
                    foreach (String wf in Directory.GetFiles(wallSrc))
                    {
                        File.Copy(wf, Path.Combine(wallDst, Path.GetFileName(wf)), overwrite: true);
                    }
                }
            }
            else
            {
                // Ensure app.cfg exists so LumosPackageManager & Shell discover it immediately
                String cfgPath = Path.Combine(targetDir, "app.cfg");
                if (!File.Exists(cfgPath))
                {
                    String execCmd = !String.IsNullOrWhiteSpace(m.ExecCommand)
                        ? m.ExecCommand
                        : (!String.IsNullOrWhiteSpace(m.Entry) ? Path.Combine(targetDir, m.Entry) : $"/opt/lumos/bin/lumos-shell --app {m.Id}");
                    StringBuilder cfg = new();
                    cfg.Append("id=").Append(m.Id).Append('\n');
                    cfg.Append("name=").Append(m.Name).Append('\n');
                    cfg.Append("category=").Append(String.IsNullOrEmpty(m.Category) ? "Apps" : m.Category).Append('\n');
                    cfg.Append("version=").Append(m.Version).Append('\n');
                    cfg.Append("publisher=").Append(m.Publisher).Append('\n');
                    cfg.Append("exec=").Append(execCmd).Append('\n');
                    if (!String.IsNullOrEmpty(m.BrandHex)) cfg.Append("brand=").Append(m.BrandHex).Append('\n');
                    if (!String.IsNullOrEmpty(m.GlyphHex)) cfg.Append("glyph=").Append(m.GlyphHex).Append('\n');
                    File.WriteAllText(cfgPath, cfg.ToString(), new UTF8Encoding(false));
                }

                // Mark native executable bit if a binary entry was unpacked on Linux
                if (OperatingSystem.IsLinux() && !String.IsNullOrWhiteSpace(m.Entry))
                {
                    String entryFull = Path.Combine(targetDir, m.Entry);
                    if (File.Exists(entryFull))
                    {
                        try { File.SetUnixFileMode(entryFull, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute); }
                        catch { }
                    }
                }

                LumosUninstalledAppsStore.RestoreApp(m.Id);
            }

            return new LumosInstallResult(true, false, sourceId, m.Id, m.Name, m.Kind, trustedVerified, $"Installed {m.Name} ({m.Version})");
        }
        catch (Exception ex)
        {
            return new LumosInstallResult(false, false, sourceId, m.Id, m.Name, m.Kind, trustedVerified, $"Install failed: {ex.Message}");
        }
    }

    public static Boolean UninstallDesignPack(String packId)
    {
        String norm = (packId ?? String.Empty).Trim().ToLowerInvariant();
        if (String.IsNullOrEmpty(norm) || norm == "mosaic") return false;
        try
        {
            String packDir = Path.Combine(PacksDir, norm);
            if (Directory.Exists(packDir)) Directory.Delete(packDir, recursive: true);
            String presFile = Path.Combine(PresentationsDir, $"{norm}.json");
            if (File.Exists(presFile)) File.Delete(presFile);
            LumosPresentationRegistry.UnregisterPack(norm);
            LumosPresentationRegistry.ReloadExternalPacks();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static LumosPackageManifest? ParseManifestJson(String json)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            String id = GetStr(root, "id").Trim().ToLowerInvariant();
            String name = GetStr(root, "name").Trim();
            if (String.IsNullOrEmpty(id) || String.IsNullOrEmpty(name)) return null;

            List<String> perms = [];
            if (root.TryGetProperty("permissions", out JsonElement pEl) && pEl.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in pEl.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String)
                    {
                        String p = item.GetString()?.Trim() ?? String.Empty;
                        if (!String.IsNullOrEmpty(p)) perms.Add(p);
                    }
                }
            }

            Dictionary<String, String> files = new(StringComparer.Ordinal);
            if (root.TryGetProperty("files", out JsonElement fEl) && fEl.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty prop in fEl.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.String)
                    {
                        files[prop.Name] = prop.Value.GetString() ?? String.Empty;
                    }
                }
            }

            return new LumosPackageManifest(
                Id: id,
                Name: name,
                Kind: GetStr(root, "kind", "app").Trim().ToLowerInvariant(),
                Version: GetStr(root, "version", "1.0.0").Trim(),
                Publisher: GetStr(root, "publisher", "Community").Trim(),
                PublisherKeyId: GetStr(root, "publisherKeyId", String.Empty).Trim(),
                Description: GetStr(root, "description", String.Empty).Trim(),
                Category: GetStr(root, "category", "Apps").Trim(),
                Entry: GetStr(root, "entry", String.Empty).Trim(),
                Icon: GetStr(root, "icon", "icon.png").Trim(),
                ExecCommand: GetStr(root, "execCommand", String.Empty).Trim(),
                BrandHex: GetStr(root, "brandHex", String.Empty).Trim(),
                GlyphHex: GetStr(root, "glyphHex", String.Empty).Trim(),
                Permissions: perms,
                Files: files);
        }
        catch
        {
            return null;
        }
    }

    public static LumosPackageSignature? ParseSignatureJson(String json)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            return new LumosPackageSignature(
                Algorithm: GetStr(root, "algorithm", "ECDSA-P256-SHA256"),
                KeyId: GetStr(root, "keyId"),
                SignatureBase64: GetStr(root, "signature"),
                SignedAtUtc: GetStr(root, "signedAtUtc"));
        }
        catch
        {
            return null;
        }
    }

    public static String SerializeManifestJson(LumosPackageManifest m)
    {
        using MemoryStream ms = new();
        using (Utf8JsonWriter w = new(ms, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteString("id", m.Id);
            w.WriteString("name", m.Name);
            w.WriteString("kind", m.Kind);
            w.WriteString("version", m.Version);
            w.WriteString("publisher", m.Publisher);
            w.WriteString("publisherKeyId", m.PublisherKeyId);
            w.WriteString("description", m.Description);
            w.WriteString("category", m.Category);
            w.WriteString("entry", m.Entry);
            w.WriteString("icon", m.Icon);
            if (!String.IsNullOrEmpty(m.ExecCommand)) w.WriteString("execCommand", m.ExecCommand);
            if (!String.IsNullOrEmpty(m.BrandHex)) w.WriteString("brandHex", m.BrandHex);
            if (!String.IsNullOrEmpty(m.GlyphHex)) w.WriteString("glyphHex", m.GlyphHex);
            w.WriteStartArray("permissions");
            for (Int32 i = 0; i < m.Permissions.Count; i++) w.WriteStringValue(m.Permissions[i]);
            w.WriteEndArray();
            w.WriteStartObject("files");
            foreach (KeyValuePair<String, String> kv in m.Files.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                w.WriteString(kv.Key, kv.Value);
            }

            w.WriteEndObject();
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static String SerializeSignatureJson(LumosPackageSignature s)
    {
        using MemoryStream ms = new();
        using (Utf8JsonWriter w = new(ms, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteString("algorithm", s.Algorithm);
            w.WriteString("keyId", s.KeyId);
            w.WriteString("signature", s.SignatureBase64);
            w.WriteString("signedAtUtc", s.SignedAtUtc);
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static void WriteZipBytes(ZipArchive zip, String entryName, Byte[] data)
    {
        ZipArchiveEntry entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using Stream es = entry.Open();
        es.Write(data, 0, data.Length);
    }

    private static Byte[] ReadZipBytes(ZipArchiveEntry entry)
    {
        using Stream es = entry.Open();
        using MemoryStream ms = new();
        es.CopyTo(ms);
        return ms.ToArray();
    }

    private static String GetStr(JsonElement root, String prop, String fallback = "") =>
        root.TryGetProperty(prop, out JsonElement el) && el.ValueKind == JsonValueKind.String
            ? (el.GetString() ?? fallback)
            : fallback;
}
