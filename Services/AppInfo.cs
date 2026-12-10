using System.Reflection;

namespace PoE2Modpack.Services;

public static class AppInfo
{
    public const string Name = "PoE 2 Essentials";
    /// <summary>The installer file name pattern the in-app updater looks for in a release of this app (see installer/PoE2Essentials.iss).</summary>
    public const string InstallerPattern = @"^PoE2Essentials-Setup.*\.exe$";

    /// <summary>The version from the project file, for example "0.2.0".</summary>
    public static string Version
    {
        get
        {
            var asm = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
            var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(info)) return info.Split('+')[0];
            return asm.GetName().Version?.ToString(3) ?? "0.0.0";
        }
    }

    public static string UserAgent => $"PoE2Essentials/{Version} (desktop tool; not affiliated with Grinding Gear Games)";
}
