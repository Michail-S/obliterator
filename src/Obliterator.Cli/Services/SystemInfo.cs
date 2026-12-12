using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Obliterator.Cli.Services;

/// <summary>The system summary shown next to the logo.</summary>
internal static class SystemInfo
{
    public static string Architecture => RuntimeInformation.OSArchitecture switch
    {
        System.Runtime.InteropServices.Architecture.X64 => "x64",
        System.Runtime.InteropServices.Architecture.Arm64 => "arm64",
        System.Runtime.InteropServices.Architecture.X86 => "x86",
        System.Runtime.InteropServices.Architecture.Arm => "arm",
        var other => other.ToString().ToLowerInvariant(),
    };

    public static string Host => Environment.UserName + "@" + Environment.MachineName;

    /// <summary>"Windows 11 Pro 24H2" or the distribution's PRETTY_NAME, with the architecture.</summary>
    public static string OperatingSystemName()
    {
        string? name = null;
        try { name = OperatingSystem.IsWindows() ? WindowsName() : LinuxName(); }
        catch { /* fall back to the runtime's description */ }
        return (name ?? RuntimeInformation.OSDescription) + " (" + Architecture + ")";
    }

    /// <summary>The Linux kernel release, or null elsewhere.</summary>
    public static string? Kernel()
    {
        if (!OperatingSystem.IsLinux()) return null;
        try { return File.ReadAllText("/proc/sys/kernel/osrelease").Trim(); }
        catch { return null; }
    }

    [SupportedOSPlatform("windows")]
    private static string? WindowsName()
    {
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        if (key?.GetValue("ProductName") is not string product) return null;
        // Windows 11 still reports "Windows 10" here; the build number tells them apart.
        if (Environment.OSVersion.Version.Build >= 22000 && product.StartsWith("Windows 10", StringComparison.Ordinal))
            product = "Windows 11" + product["Windows 10".Length..];
        return key.GetValue("DisplayVersion") is string release && release.Length > 0 ? product + " " + release : product;
    }

    private static string? LinuxName()
    {
        foreach (var file in new[] { "/etc/os-release", "/usr/lib/os-release" })
        {
            if (!File.Exists(file)) continue;
            foreach (var line in File.ReadLines(file))
            {
                if (!line.StartsWith("PRETTY_NAME=", StringComparison.Ordinal)) continue;
                string value = line["PRETTY_NAME=".Length..].Trim();
                if (value.Length >= 2 && value[0] is '"' or '\'' && value[^1] == value[0]) value = value[1..^1];
                return value.Length > 0 ? value : null;
            }
        }
        return null;
    }

    /// <summary>Shows the home folder as "~" on Linux, where that is the convention.</summary>
    public static string ShortenHome(string path)
    {
        if (OperatingSystem.IsWindows()) return path;
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length <= 1) return path;
        if (path == home) return "~";
        return path.StartsWith(home + "/", StringComparison.Ordinal) ? "~" + path[home.Length..] : path;
    }
}
