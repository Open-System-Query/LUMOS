using System.Text;

namespace LUMOS.Core;

public enum LumosPermission
{
    HardwareBacklight,
    HardwareAudio,
    HardwareFmRadio,
    HardwareCamera,
    HardwareNetwork,
    StorageMedia,
    StorageFiles,
    SystemPackages,
    SystemProcessControl
}

public sealed record LumosPermissionDescriptor(
    LumosPermission Permission,
    String Code,
    String Title,
    String Description,
    Boolean IsHardware);

/// <summary>
/// First-party LUMOS OS capability &amp; hardware permissions manager.
/// Parses declared permissions from /opt/lumos/apps/&lt;id&gt;/app.cfg, persists per-app
/// grants/denials in /data/lumos/permissions.cfg, enforces access before hardware/OS calls,
/// and exports LUMOS_GRANTED_PERMS to spawned standalone app processes.
/// </summary>
public sealed class LumosPermissionManager
{
    private const String StorePath = "/data/lumos/permissions.cfg";

    public static IReadOnlyList<LumosPermissionDescriptor> AllPermissions { get; } =
    [
        new(LumosPermission.HardwareBacklight, "hardware.backlight", "Display & Key Lighting", "Adjust screen brightness and capacitive key glow", true),
        new(LumosPermission.HardwareAudio, "hardware.audio", "Audio & Speaker", "Play sound through speakers or wired earphones", true),
        new(LumosPermission.HardwareFmRadio, "hardware.fm_radio", "FM Radio Tuner", "Control FM radio tuner hardware and headset antenna", true),
        new(LumosPermission.HardwareCamera, "hardware.camera", "Camera Sensors", "Access rear and front V4L2 camera hardware", true),
        new(LumosPermission.HardwareNetwork, "hardware.network", "Network & Wi-Fi", "Connect to the internet and manage Wi-Fi state", true),
        new(LumosPermission.StorageMedia, "storage.media", "Music & Photos", "Read and organize your audio and photo library", false),
        new(LumosPermission.StorageFiles, "storage.files", "Files & Storage", "Browse and modify documents and user files", false),
        new(LumosPermission.SystemPackages, "system.packages", "Software Packages", "Search, install, and remove Linux and LUMOS apps", false),
        new(LumosPermission.SystemProcessControl, "system.process", "App & Power Control", "Manage running processes and device power state", false)
    ];

    private readonly Dictionary<String, HashSet<LumosPermission>> _declared = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<String, Boolean> _overrides = new(StringComparer.OrdinalIgnoreCase);

    public LumosPermissionManager()
    {
        RegisterBuiltInDeclarations();
        LoadOverrides();
    }

    public IReadOnlyList<LumosPermission> GetDeclaredPermissions(String appId)
    {
        if (_declared.TryGetValue(appId, out HashSet<LumosPermission>? set))
        {
            return [.. set];
        }

        return [];
    }

    public void RegisterDeclaration(String appId, IEnumerable<LumosPermission> permissions)
    {
        if (!_declared.TryGetValue(appId, out HashSet<LumosPermission>? set))
        {
            set = [];
            _declared[appId] = set;
        }

        foreach (LumosPermission p in permissions)
        {
            set.Add(p);
        }
    }

    public void ParseManifestPermissions(String appId, String csvCodes)
    {
        if (String.IsNullOrWhiteSpace(csvCodes))
        {
            return;
        }

        String[] tokens = csvCodes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        List<LumosPermission> list = [];
        for (Int32 i = 0; i < tokens.Length; i++)
        {
            if (TryParseCode(tokens[i], out LumosPermission perm))
            {
                list.Add(perm);
            }
        }

        if (list.Count > 0)
        {
            RegisterDeclaration(appId, list);
        }
    }

    public Boolean IsGranted(String appId, LumosPermission permission)
    {
        String key = MakeKey(appId, permission);
        if (_overrides.TryGetValue(key, out Boolean explicitDecision))
        {
            return explicitDecision;
        }

        // First-party declared permissions default to granted until revoked by the user
        if (_declared.TryGetValue(appId, out HashSet<LumosPermission>? set) && set.Contains(permission))
        {
            return true;
        }

        return false;
    }

    public void SetGranted(String appId, LumosPermission permission, Boolean granted)
    {
        _overrides[MakeKey(appId, permission)] = granted;
        SaveOverrides();
    }

    public String BuildGrantedEnvCsv(String appId)
    {
        List<String> granted = [];
        IReadOnlyList<LumosPermission> decl = GetDeclaredPermissions(appId);
        for (Int32 i = 0; i < decl.Count; i++)
        {
            if (IsGranted(appId, decl[i]))
            {
                granted.Add(GetCode(decl[i]));
            }
        }

        return granted.Count == 0 ? "none" : String.Join(',', granted);
    }

    public void ReloadOverrides()
    {
        _overrides.Clear();
        LoadOverrides();
    }

    public static Boolean CurrentProcessHasPermission(LumosPermission permission)
    {
        String? env = Environment.GetEnvironmentVariable("LUMOS_GRANTED_PERMS");
        if (env is null)
        {
            return true;
        }

        if (env.Length == 0 || String.Equals(env, "none", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        String code = GetCode(permission);
        String[] parts = env.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (Int32 i = 0; i < parts.Length; i++)
        {
            if (String.Equals(parts[i], code, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static String GetCode(LumosPermission permission)
    {
        for (Int32 i = 0; i < AllPermissions.Count; i++)
        {
            if (AllPermissions[i].Permission == permission)
            {
                return AllPermissions[i].Code;
            }
        }

        return permission.ToString().ToLowerInvariant();
    }

    public static LumosPermissionDescriptor? Describe(LumosPermission permission)
    {
        for (Int32 i = 0; i < AllPermissions.Count; i++)
        {
            if (AllPermissions[i].Permission == permission)
            {
                return AllPermissions[i];
            }
        }

        return null;
    }

    public static Boolean TryParseCode(String code, out LumosPermission permission)
    {
        for (Int32 i = 0; i < AllPermissions.Count; i++)
        {
            if (String.Equals(AllPermissions[i].Code, code, StringComparison.OrdinalIgnoreCase))
            {
                permission = AllPermissions[i].Permission;
                return true;
            }
        }

        permission = default;
        return false;
    }

    private void RegisterBuiltInDeclarations()
    {
        RegisterDeclaration("browser", [LumosPermission.HardwareNetwork]);
        RegisterDeclaration("mail", [LumosPermission.HardwareNetwork, LumosPermission.StorageFiles]);
        RegisterDeclaration("messenger", [LumosPermission.HardwareNetwork, LumosPermission.StorageFiles]);
        RegisterDeclaration("video", [LumosPermission.HardwareAudio, LumosPermission.StorageMedia]);
        RegisterDeclaration("calendar", [LumosPermission.HardwareNetwork]);
        RegisterDeclaration("weather", [LumosPermission.HardwareNetwork]);
        RegisterDeclaration("maps", [LumosPermission.HardwareNetwork, LumosPermission.StorageFiles]);
        RegisterDeclaration("radio", [LumosPermission.HardwareFmRadio, LumosPermission.HardwareAudio]);
        RegisterDeclaration("music", [LumosPermission.HardwareAudio, LumosPermission.StorageMedia]);
        RegisterDeclaration("photos", [LumosPermission.StorageMedia]);
        RegisterDeclaration("files", [LumosPermission.StorageFiles, LumosPermission.StorageMedia]);
        RegisterDeclaration("notes", [LumosPermission.StorageFiles]);
        RegisterDeclaration("tasks", [LumosPermission.StorageFiles]);
        RegisterDeclaration("people", [LumosPermission.StorageFiles]);
        RegisterDeclaration("compass", []);
        RegisterDeclaration("recorder", [LumosPermission.HardwareAudio, LumosPermission.StorageMedia]);
        RegisterDeclaration("calculator", []);
        RegisterDeclaration("clock", [LumosPermission.HardwareAudio]);
        RegisterDeclaration("terminal", [LumosPermission.StorageFiles, LumosPermission.SystemProcessControl]);
        RegisterDeclaration("settings", [LumosPermission.HardwareBacklight, LumosPermission.HardwareNetwork, LumosPermission.SystemProcessControl]);
        RegisterDeclaration("camera", [LumosPermission.HardwareCamera, LumosPermission.StorageMedia]);
    }

    private static String MakeKey(String appId, LumosPermission perm) => $"{appId}:{GetCode(perm)}";

    private void LoadOverrides()
    {
        try
        {
            if (!OperatingSystem.IsLinux() || !File.Exists(StorePath))
            {
                return;
            }

            String[] lines = File.ReadAllLines(StorePath);
            for (Int32 i = 0; i < lines.Length; i++)
            {
                Int32 eq = lines[i].IndexOf('=');
                if (eq <= 0)
                {
                    continue;
                }

                String k = lines[i][..eq].Trim();
                String v = lines[i][(eq + 1)..].Trim();
                _overrides[k] = String.Equals(v, "allow", StringComparison.OrdinalIgnoreCase);
            }
        }
        catch
        {
            // Ignore unreadable permissions file.
        }
    }

    private void SaveOverrides()
    {
        try
        {
            if (!OperatingSystem.IsLinux())
            {
                return;
            }

            Directory.CreateDirectory("/data/lumos");
            StringBuilder sb = new();
            foreach (KeyValuePair<String, Boolean> kv in _overrides)
            {
                sb.Append(kv.Key).Append('=').AppendLine(kv.Value ? "allow" : "deny");
            }

            File.WriteAllText(StorePath, sb.ToString());
        }
        catch
        {
            // Ignore permission persistence error on read-only host.
        }
    }
}
