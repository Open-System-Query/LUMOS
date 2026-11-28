namespace LUMOS.Shell;

internal static class Program
{
    private static Int32 Main(String[] args)
    {
        LumosNetHttp.EnsureSslCertEnv();
        LumosAppBootstrap.RegisterAll();

        // Headless on-device .lumos package management (used by LDB & Terminal):
        // lumos-shell --list-apps | --install <file.lumos> [--source usb] | --uninstall <id>
        if (args.Length >= 1 && String.Equals(args[0], "--list-apps", StringComparison.OrdinalIgnoreCase))
        {
            HashSet<String> hidden = LumosUninstalledAppsStore.LoadHiddenSet();
            IReadOnlyList<LumosAppManifest> apps = LumosAppRegistry.AllManifests;
            for (Int32 a = 0; a < apps.Count; a++)
            {
                LumosAppManifest app = apps[a];
                if (hidden.Contains(app.Id)) continue;
                Console.WriteLine($"app\t{app.Id}\t{app.DisplayName}\t{app.Category}\t{(LumosUninstalledAppsStore.CanUninstall(app.Id) ? "uninstallable" : "protected")}");
            }

            foreach (LUMOS.UI.LumosPresentationPack pack in LUMOS.UI.LumosPresentationRegistry.InstalledPacks)
            {
                Console.WriteLine($"design-pack\t{pack.Id}\t{pack.Name}\t{pack.Version}\t{(pack.Id == "mosaic" ? "protected" : "uninstallable")}");
            }

            return 0;
        }

        if (args.Length >= 2 && String.Equals(args[0], "--install", StringComparison.OrdinalIgnoreCase))
        {
            String pkgPath = args[1];
            String srcId = "usb";
            for (Int32 j = 2; j < args.Length - 1; j++)
            {
                if (String.Equals(args[j], "--source", StringComparison.OrdinalIgnoreCase)) srcId = args[++j];
            }

            LumosInstallResult res = LumosPackageInstaller.InstallPackage(pkgPath, srcId);
            Console.WriteLine($"{(res.Success ? "OK" : (res.SideloadBlocked ? "BLOCKED" : "ERROR"))}: {res.Message}");
            return res.Success ? 0 : 1;
        }

        if (args.Length >= 2 && String.Equals(args[0], "--uninstall", StringComparison.OrdinalIgnoreCase))
        {
            String targetId = args[1].Trim().ToLowerInvariant();
            if (LumosPackageInstaller.UninstallDesignPack(targetId))
            {
                Console.WriteLine($"OK: Uninstalled design pack '{targetId}'");
                return 0;
            }

            if (LumosUninstalledAppsStore.UninstallApp(targetId))
            {
                Console.WriteLine($"OK: Uninstalled app '{targetId}'");
                return 0;
            }

            Console.WriteLine($"ERROR: Cannot uninstall '{targetId}' (protected or not installed)");
            return 1;
        }

        // Soft startup boot chime mode: lumos-shell --boot-chime [wavPath] [softVolPct]
        for (Int32 i = 0; i < args.Length; i++)
        {
            if (String.Equals(args[i], "--boot-chime", StringComparison.OrdinalIgnoreCase))
            {
                String wav = (i + 1 < args.Length && !args[i + 1].StartsWith('-'))
                    ? args[i + 1]
                    : "/opt/lumos/media/Horizon.wav";
                Int32 volPct = 28;
                if (i + 2 < args.Length && Int32.TryParse(args[i + 2], out Int32 parsedVol))
                {
                    volPct = parsedVol;
                }

                return LumosAlsaAudioEngine.PlayBootChime(wav, volPct);
            }
        }

        // Offscreen 1080x1920 (or 1920x1080 --landscape) PNG snapshot verification mode:
        // lumos-shell --snapshot <today|allapps|appId> <out.png> [--dark] [--landscape] [--wait <ms>] [--tab <n>]
        for (Int32 i = 0; i < args.Length - 2; i++)
        {
            if (String.Equals(args[i], "--snapshot", StringComparison.OrdinalIgnoreCase))
            {
                String target = args[i + 1];
                String outPng = args[i + 2];
                Boolean dark = false;
                Boolean landscape = false;
                Int32 waitMs = 0;
                Int32 tabIdx = 0;
                Int32 scrollPx = 0;
                Int32 dragX = 0;
                Int32 dragY = 0;
                Boolean dumpBlocks = false;
                for (Int32 j = i + 3; j < args.Length; j++)
                {
                    if (String.Equals(args[j], "--dark", StringComparison.OrdinalIgnoreCase)) dark = true;
                    else if (String.Equals(args[j], "--landscape", StringComparison.OrdinalIgnoreCase)) landscape = true;
                    else if (String.Equals(args[j], "--dump-blocks", StringComparison.OrdinalIgnoreCase)) dumpBlocks = true;
                    else if (String.Equals(args[j], "--wait", StringComparison.OrdinalIgnoreCase) && j + 1 < args.Length)
                    {
                        _ = Int32.TryParse(args[++j], out waitMs);
                    }
                    else if (String.Equals(args[j], "--tab", StringComparison.OrdinalIgnoreCase) && j + 1 < args.Length)
                    {
                        _ = Int32.TryParse(args[++j], out tabIdx);
                    }
                    else if (String.Equals(args[j], "--scroll", StringComparison.OrdinalIgnoreCase) && j + 1 < args.Length)
                    {
                        _ = Int32.TryParse(args[++j], out scrollPx);
                    }
                    else if (String.Equals(args[j], "--drag-x", StringComparison.OrdinalIgnoreCase) && j + 1 < args.Length)
                    {
                        _ = Int32.TryParse(args[++j], out dragX);
                    }
                    else if (String.Equals(args[j], "--drag-y", StringComparison.OrdinalIgnoreCase) && j + 1 < args.Length)
                    {
                        _ = Int32.TryParse(args[++j], out dragY);
                    }
                }

                using LiteShellRuntime snapRt = new(target);
                return snapRt.RenderOffscreenSnapshot(outPng, dark, waitMs, tabIdx, landscape, scrollPx, dragX, dragY, dumpBlocks);
            }
        }

        String? appId = null;

        // 1. Check explicit --app <id> CLI argument (last occurrence wins)
        for (Int32 i = 0; i < args.Length - 1; i++)
        {
            if (String.Equals(args[i], "--app", StringComparison.OrdinalIgnoreCase))
            {
                appId = args[i + 1];
            }
        }

        // 2. Otherwise inspect argv[0] / process path basename (e.g. /opt/lumos/apps/music/lumos-music -> "music")
        if (String.IsNullOrEmpty(appId))
        {
            String? procPath = Environment.ProcessPath;
            if (!String.IsNullOrEmpty(procPath))
            {
                String baseName = Path.GetFileNameWithoutExtension(procPath).ToLowerInvariant();
                if (baseName.StartsWith("lumos-", StringComparison.Ordinal) &&
                    !String.Equals(baseName, "lumos-shell", StringComparison.Ordinal))
                {
                    appId = baseName["lumos-".Length..];
                }
            }
        }

        // 3. Fallback to LUMOS_APP_ID environment variable if launched via symlink whose ProcessPath resolves to target
        if (String.IsNullOrEmpty(appId))
        {
            String? envId = Environment.GetEnvironmentVariable("LUMOS_APP_ID");
            if (!String.IsNullOrEmpty(envId))
            {
                appId = envId;
            }
        }

        using LiteShellRuntime runtime = new(appId);
        return runtime.Run();
    }
}
