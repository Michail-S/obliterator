using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Obliterator.Core;

public sealed record SelfTestResult(bool Passed, string Summary, TimeSpan Elapsed, DateTime WhenUtc);

public sealed record EngineBenchmark(double DiskWriteBytesPerSecond, double RandomBytesPerSecond, DateTime WhenUtc)
{
    /// <summary>The bottleneck for a random pass: the generator runs double-buffered alongside the disk.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public double RandomPassBytesPerSecond => Math.Min(DiskWriteBytesPerSecond, RandomBytesPerSecond);
}

/// <summary>
/// Start-up checks that the wipe engine works on this machine, and a measurement of how fast it is.
/// Everything runs against throw-away files in the temp folder; nothing the user owns is touched.
/// </summary>
public static class EngineDiagnostics
{
    private static readonly byte[] Marker = Encoding.ASCII.GetBytes("OBLITERATOR-SELFTEST-MARKER-01|");

    /// <summary>
    /// Writes two probe files with a known marker, overwrites them with a 3-pass method and checks
    /// byte by byte that no trace of the marker remains in the overwritten length (rounded up to the
    /// cluster), then shreds the whole probe folder and checks that nothing — not even a renamed
    /// file — is left behind.
    /// </summary>
    public static async Task<SelfTestResult> RunSelfTestAsync(CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        string dir = Path.Combine(Path.GetTempPath(), "obliterator-selftest-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant());
        try
        {
            Directory.CreateDirectory(dir);
            string big = Path.Combine(dir, "probe.bin");
            string tiny = Path.Combine(dir, "tiny.txt");
            WriteMarkerFile(big, 200 * 1024 + 123); // not cluster aligned: exercises the slack overwrite
            WriteMarkerFile(tiny, 300);             // small enough to live inside the NTFS file table

            var overwrite = new ShredOptions
            {
                Method = WipeMethods.Dod3, Verify = true, DeleteAfterWipe = false,
                SkipTruncateForTests = true, RenamePasses = 0,
            };
            var first = await new Shredder().ShredAsync([big, tiny], overwrite, null, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested(); // the shredder reports cancellation instead of throwing
            if (first.ErrorCount > 0)
                return Fail(sw, "overwrite reported an error: " + first.Issues.FirstOrDefault()?.Message);

            foreach (var (path, length) in new[] { (big, 200 * 1024 + 123), (tiny, 300) })
            {
                byte[] data = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
                if (data.Length < length) return Fail(sw, "a probe file shrank during overwrite");
                if (data.AsSpan().IndexOf(Marker.AsSpan(0, 16)) >= 0) return Fail(sw, "original data survived the overwrite");
                if (!data.AsSpan().ContainsAnyExcept((byte)0)) return Fail(sw, "the final random pass was not written");
            }

            var shred = new ShredOptions { Method = WipeMethods.Nist, Verify = true, RenamePasses = 3 };
            var second = await new Shredder().ShredAsync([dir], shred, null, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (second.ErrorCount > 0)
                return Fail(sw, "delete reported an error: " + second.Issues.FirstOrDefault()?.Message);
            if (Directory.Exists(dir)) return Fail(sw, "the probe folder was not removed");

            return new SelfTestResult(true, "3-pass overwrite verified byte-for-byte, names scrubbed, nothing left behind", sw.Elapsed, DateTime.UtcNow);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return Fail(sw, ex.Message);
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    private static SelfTestResult Fail(Stopwatch sw, string why) => new(false, "Self-test failed: " + why, sw.Elapsed, DateTime.UtcNow);

    private static void WriteMarkerFile(string path, int length)
    {
        var data = new byte[length];
        for (int i = 0; i < length; i++) data[i] = Marker[i % Marker.Length];
        File.WriteAllBytes(path, data);
    }

    /// <summary>
    /// Measures the two things that bound shredding speed: how fast the OS random generator produces
    /// bytes, and how fast the temp drive accepts write-through data (the same mode the shredder uses).
    /// Time-boxed so it never stalls start-up on a slow drive.
    /// </summary>
    public static async Task<EngineBenchmark> MeasureThroughputAsync(CancellationToken ct = default)
    {
        double rng = await Task.Run(() => MeasureRandom(TimeSpan.FromMilliseconds(120)), ct).ConfigureAwait(false);
        double disk = await Task.Run(() => MeasureDisk(TimeSpan.FromMilliseconds(500), 48L * 1024 * 1024, ct), ct).ConfigureAwait(false);
        return new EngineBenchmark(disk, rng, DateTime.UtcNow);
    }

    private static double MeasureRandom(TimeSpan budget)
    {
        var buffer = new byte[FileWiper.ChunkSize];
        long total = 0;
        var sw = Stopwatch.StartNew();
        do
        {
            RandomNumberGenerator.Fill(buffer);
            total += buffer.Length;
        } while (sw.Elapsed < budget && total < 512L * 1024 * 1024);
        return total / Math.Max(sw.Elapsed.TotalSeconds, 1e-6);
    }

    private static double MeasureDisk(TimeSpan budget, long maxBytes, CancellationToken ct)
    {
        string path = Path.Combine(Path.GetTempPath(), "obliterator-bench-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant() + ".tmp");
        var buffer = new byte[FileWiper.ChunkSize];
        RandomNumberGenerator.Fill(buffer); // incompressible, like a real random pass
        long total = 0;
        var sw = new Stopwatch();
        try
        {
            using var fs = new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                Options = FileOptions.WriteThrough, BufferSize = 0,
            });
            sw.Start();
            while (total < maxBytes && sw.Elapsed < budget)
            {
                ct.ThrowIfCancellationRequested();
                fs.Write(buffer);
                total += buffer.Length;
            }
            fs.Flush(flushToDisk: true);
            sw.Stop();
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
        return total / Math.Max(sw.Elapsed.TotalSeconds, 1e-6);
    }

    /// <summary>Estimated wall time to shred <paramref name="bytes"/> with the given method on this machine.</summary>
    public static TimeSpan Estimate(long bytes, WipeMethod method, bool zeroFinish, bool verify, EngineBenchmark bench)
    {
        if (bytes <= 0 || bench.DiskWriteBytesPerSecond <= 0) return TimeSpan.Zero;
        // A stored benchmark without a generator rate falls back to the disk rate instead of dividing by zero.
        double randomRate = bench.RandomBytesPerSecond > 0 ? bench.RandomPassBytesPerSecond : bench.DiskWriteBytesPerSecond;
        double seconds = 0;
        foreach (var pass in WipeMethods.PassesFor(method, zeroFinish))
            seconds += bytes / (pass.IsRandom ? randomRate : bench.DiskWriteBytesPerSecond);
        if (verify) seconds += bytes / (bench.DiskWriteBytesPerSecond * 1.5); // uncached reads are usually faster than writes
        return seconds < TimeSpan.MaxValue.TotalSeconds ? TimeSpan.FromSeconds(seconds) : TimeSpan.MaxValue;
    }
}

public enum StorageMedia { Unknown, Rotational, SolidState }

public sealed record DriveSnapshot(string Root, string Label, string Format, long Free, long Total, bool Removable, StorageMedia Media);

/// <summary>Lists real, writable volumes and tells spinning disks from flash (which matters for what overwriting can promise).</summary>
public static class DriveScanner
{
    private static readonly HashSet<string> VirtualFileSystems = new(StringComparer.OrdinalIgnoreCase)
    {
        "proc", "sysfs", "tmpfs", "devtmpfs", "squashfs", "overlay", "devpts", "cgroup2", "cgroup", "fuse.portal", "nsfs",
        "efivarfs", "autofs", "bpf", "tracefs", "debugfs", "securityfs", "pstore", "configfs", "mqueue", "hugetlbfs",
        "binfmt_misc", "fusectl", "ramfs",
    };

    public static List<DriveSnapshot> Scan()
    {
        var list = new List<DriveSnapshot>();
        DriveInfo[] all;
        try { all = DriveInfo.GetDrives(); } catch { return list; }
        foreach (var d in all)
        {
            try
            {
                // Type first: IsReady touches the volume, which can block for a long time on a dead network mount.
                if (d.DriveType is not (DriveType.Fixed or DriveType.Removable) || !d.IsReady) continue;
                if (VirtualFileSystems.Contains(d.DriveFormat)) continue;
                string root = d.RootDirectory.FullName;
                if (!OperatingSystem.IsWindows() && (root.StartsWith("/boot") || root.StartsWith("/snap") || root.StartsWith("/proc")
                                                     || root.StartsWith("/sys") || root.StartsWith("/run"))) continue;
                string label = OperatingSystem.IsWindows()
                    ? $"{(string.IsNullOrWhiteSpace(d.VolumeLabel) ? "Local Disk" : d.VolumeLabel)} ({root.TrimEnd('\\')})"
                    : root;
                list.Add(new DriveSnapshot(root, label, d.DriveFormat, d.AvailableFreeSpace, d.TotalSize,
                    d.DriveType == DriveType.Removable, DetectMedia(root)));
            }
            catch { }
        }
        return list;
    }

    public static StorageMedia DetectMedia(string root)
    {
        try
        {
            if (OperatingSystem.IsWindows())
                return Native.WinNative.GetSeekPenalty(root) switch { true => StorageMedia.Rotational, false => StorageMedia.SolidState, _ => StorageMedia.Unknown };
            return DetectLinuxMedia(root);
        }
        catch { return StorageMedia.Unknown; }
    }

    private static StorageMedia DetectLinuxMedia(string mountPoint)
    {
        // /proc/self/mounts: "<device> <mountpoint> <fstype> ..." (spaces in paths are escaped as \040)
        string? device = null;
        foreach (var line in File.ReadLines("/proc/self/mounts"))
        {
            var parts = line.Split(' ');
            if (parts.Length < 2) continue;
            if (parts[1].Replace("\\040", " ") == mountPoint.TrimEnd('/') || (mountPoint == "/" && parts[1] == "/")) device = parts[0];
        }
        if (device is null || !device.StartsWith("/dev/")) return StorageMedia.Unknown;

        var resolved = new FileInfo(device).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? device; // /dev/mapper/x -> /dev/dm-0
        string name = Path.GetFileName(resolved);
        string sys = Path.Combine("/sys/class/block", name);
        string real = new DirectoryInfo(sys).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? sys;
        if (File.Exists(Path.Combine(real, "partition"))) real = Path.GetDirectoryName(real)!; // partition -> whole disk
        string flag = Path.Combine(real, "queue", "rotational");
        if (!File.Exists(flag)) return StorageMedia.Unknown;
        return File.ReadAllText(flag).Trim() == "1" ? StorageMedia.Rotational : StorageMedia.SolidState;
    }
}
