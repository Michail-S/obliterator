using System.Reflection;

namespace Obliterator.App;

/// <summary>Product naming in one place.</summary>
internal static class Brand
{
    public const string Name = "Obliterator";
    /// <summary>Second line of the splash wordmark.</summary>
    public const string Tagline = "File Shredder";
    public const string Year = "2026";

    /// <summary>Product version, taken from the assembly (set at build time with -p:Version=x.y.z).</summary>
    public static string Version { get; } = ReadVersion();

    private static string ReadVersion()
    {
        var assembly = typeof(Brand).Assembly;
        string? info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrEmpty(info)) return assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        int plus = info.IndexOf('+'); // drop the "+<commit hash>" suffix the SDK appends
        return plus >= 0 ? info[..plus] : info;
    }
}
