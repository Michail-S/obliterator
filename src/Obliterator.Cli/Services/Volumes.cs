using System.Collections.Concurrent;
using Obliterator.Core;

namespace Obliterator.Cli.Services;

/// <summary>Which volume a path is on, and whether that volume is flash (where overwriting promises less).</summary>
internal static class Volumes
{
    private static readonly ConcurrentDictionary<string, StorageMedia> MediaCache = new(StringComparer.Ordinal);

    /// <summary>The drive root (Windows) or the mount point (Linux) that holds <paramref name="path"/>.</summary>
    public static string? RootOf(string path)
    {
        try
        {
            string full = Path.GetFullPath(path);
            if (OperatingSystem.IsWindows()) return Path.GetPathRoot(full);
            // The longest mount point that contains the path.
            return DriveInfo.GetDrives()
                .Select(d => d.RootDirectory.FullName)
                .Where(m => full == m || full.StartsWith(m.TrimEnd('/') + "/", StringComparison.Ordinal))
                .MaxBy(m => m.Length) ?? "/";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public static StorageMedia MediaOf(string path) =>
        RootOf(path) is { } root ? MediaCache.GetOrAdd(root, DriveScanner.DetectMedia) : StorageMedia.Unknown;
}
