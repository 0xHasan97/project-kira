using System.Reflection;

namespace Kira.Core;

/// <summary>Single version source: Directory.Build.props feeds the assembly informational version.</summary>
public static class VersionInfo
{
    public static string Current
    {
        get
        {
            var raw = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                      ?? Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                      ?? "0.0.0";
            var plus = raw.IndexOf('+');
            return plus >= 0 ? raw[..plus] : raw;
        }
    }
}
