using System.Reflection;

namespace Obliterator.Cli;

/// <summary>Naming and version in one place.</summary>
internal static class Product
{
    public const string Name = "Obliterator";
    public const string Command = "obliterator-cli";
    public const string Tagline = "Secure file shredder";

    /// <summary>Product version, taken from the assembly (set at build time with -p:Version=x.y.z).</summary>
    public static string Version { get; } = ReadVersion();

    /// <summary>"Recycle Bin" on Windows, "Trash" elsewhere: the name users know their bin by.</summary>
    public static string BinName { get; } = OperatingSystem.IsWindows() ? "Recycle Bin" : "Trash";

    private static string ReadVersion()
    {
        var assembly = typeof(Product).Assembly;
        string? info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrEmpty(info)) return assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        int plus = info.IndexOf('+'); // drop the "+<commit hash>" suffix the SDK appends
        return plus >= 0 ? info[..plus] : info;
    }
}
