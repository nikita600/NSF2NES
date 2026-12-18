using System.Reflection;

namespace NSF2NES.Cli;

/// <summary>Release version, set by release.bat through -p:Version. "0.0.0" in a plain dev build.</summary>
public static class AppVersion
{
    public static string Current { get; } = Read();

    private static string Read()
    {
        var info = typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        // Drop the "+commit" suffix the SDK appends.
        return info?.Split('+')[0] ?? "0.0.0";
    }
}
