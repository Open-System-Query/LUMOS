namespace LUMOS.Shell;

/// <summary>
/// Registers all LUMOS applications composed into this OS image via apps.json / apps.generated.targets.
/// Compiles cleanly with zero external app dependencies when building bare LUMOS OS.
/// </summary>
internal static partial class LumosAppBootstrap
{
    public static void RegisterAll() => RegisterExternalApps();
    static partial void RegisterExternalApps();
}
