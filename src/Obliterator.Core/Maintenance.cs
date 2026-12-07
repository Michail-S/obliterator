using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;

namespace Obliterator.Core;

/// <summary>Start-up housekeeping: binary fingerprint and clean-up after interrupted runs.</summary>
public static class Maintenance
{
    /// <summary>SHA-256 of a file as lowercase hex (used to fingerprint the running executable).</summary>
    public static async Task<string> Sha256Async(string path, CancellationToken ct = default)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan | FileOptions.Asynchronous);
        byte[] hash = await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public sealed record CleanupResult(int Items, long Bytes);

    /// <summary>
    /// Removes what an interrupted run can leave behind: free-space fill folders (".obliterator-free-*", which
    /// can hold gigabytes after a crash or power loss), self-test / benchmark probes, and the
    /// ".old" / ".new" copies an in-place update uses. Only items untouched for <paramref name="minAge"/>
    /// are removed, so a wipe running in another process is never disturbed. Their content is random
    /// data written by us, so a plain delete is enough.
    /// </summary>
    public static CleanupResult CleanLeftovers(IEnumerable<string> searchDirectories, IEnumerable<string> extraFiles, TimeSpan minAge)
    {
        int items = 0;
        long bytes = 0;
        var cutoff = DateTime.UtcNow - minAge;
        foreach (var dir in searchDirectories.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string[] candidates;
            try
            {
                if (!Directory.Exists(dir)) continue;
                candidates = Directory.GetDirectories(dir, ".obliterator-free-*")
                    .Concat(Directory.GetDirectories(dir, "obliterator-selftest-*"))
                    .Concat(Directory.GetFiles(dir, "obliterator-bench-*.tmp"))
                    .ToArray();
            }
            catch { continue; }
            foreach (var path in candidates)
            {
                try
                {
                    if (Directory.Exists(path))
                    {
                        var info = new DirectoryInfo(path);
                        if (info.LinkTarget is not null) continue; // never follow links
                        var files = info.EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).ToList();
                        var newest = files.Select(f => f.LastWriteTimeUtc).DefaultIfEmpty(info.LastWriteTimeUtc).Max();
                        if (newest > cutoff) continue;
                        long size = files.Sum(f => f.Length);
                        info.Delete(recursive: true);
                        items++;
                        bytes += size;
                    }
                    else if (File.GetLastWriteTimeUtc(path) <= cutoff)
                    {
                        long size = new FileInfo(path).Length;
                        File.Delete(path);
                        items++;
                        bytes += size;
                    }
                }
                catch { /* in use or no access: try again next launch */ }
            }
        }
        foreach (var file in extraFiles)
        {
            try
            {
                if (!File.Exists(file) || File.GetLastWriteTimeUtc(file) > cutoff) continue;
                long size = new FileInfo(file).Length;
                File.Delete(file);
                items++;
                bytes += size;
            }
            catch { }
        }
        return new CleanupResult(items, bytes);
    }
}

/// <summary>
/// Statistical health checks on the OS random generator that feeds every random pass, using the
/// FIPS 140-2 power-up tests (monobit, poker, runs, long run) on 20,000-bit samples plus a byte
/// chi-square test, which also rejects a histogram that is too perfectly flat (e.g. a counter).
/// A stuck generator fails every sample; a healthy one fails a single sample only rarely, so a
/// small number of failed samples is tolerated.
/// </summary>
public static class RandomHealth
{
    public sealed record Result(bool Passed, int Samples, int FailedSamples, double ChiSquare);
    internal delegate void Filler(Span<byte> buffer);

    public static Result Run(int samples = 16) => Run(samples, static b => RandomNumberGenerator.Fill(b));

    internal static Result Run(int samples, Filler fill)
    {
        var buffer = new byte[2500]; // 20,000 bits
        int failed = 0;
        for (int i = 0; i < samples; i++)
        {
            fill(buffer);
            if (!Fips140Sample(buffer)) failed++;
        }

        // Chi-square over 1 MiB of bytes: 255 degrees of freedom, expected ≈ 255 ± 23.
        var big = new byte[1 << 20];
        double chi = ChiSquare(big, fill);
        if (chi is < 170 or > 350) chi = ChiSquare(big, fill); // one retest, so a rare outlier doesn't fail a healthy generator
        bool chiOk = chi is >= 170 and <= 350;

        return new Result(failed <= Math.Max(1, samples / 8) && chiOk, samples, failed, chi);
    }

    private static double ChiSquare(byte[] data, Filler fill)
    {
        fill(data);
        var counts = new long[256];
        foreach (byte b in data) counts[b]++;
        double expected = data.Length / 256.0, chi = 0;
        foreach (long c in counts) chi += (c - expected) * (c - expected) / expected;
        return chi;
    }

    /// <summary>FIPS 140-2 §4.9.1 statistical tests on exactly 20,000 bits.</summary>
    internal static bool Fips140Sample(ReadOnlySpan<byte> s)
    {
        // Monobit
        int ones = 0;
        foreach (byte b in s) ones += System.Numerics.BitOperations.PopCount(b);
        if (ones <= 9725 || ones >= 10275) return false;

        // Poker (4-bit nibbles)
        Span<int> f = stackalloc int[16];
        foreach (byte b in s) { f[b >> 4]++; f[b & 0xF]++; }
        double sum = 0;
        foreach (int v in f) sum += (double)v * v;
        double x = 16.0 / 5000 * sum - 5000;
        if (x <= 2.16 || x >= 46.17) return false;

        // Runs and long run
        Span<int> runs0 = stackalloc int[7], runs1 = stackalloc int[7];
        int current = -1, length = 0;
        for (int i = 0; i < s.Length * 8; i++)
        {
            int bit = (s[i >> 3] >> (7 - (i & 7))) & 1;
            if (bit == current) { length++; continue; }
            if (current >= 0 && !Count(current, length, runs0, runs1)) return false;
            current = bit;
            length = 1;
        }
        if (!Count(current, length, runs0, runs1)) return false;

        ReadOnlySpan<int> lo = [0, 2315, 1114, 527, 240, 103, 103];
        ReadOnlySpan<int> hi = [0, 2685, 1386, 723, 384, 209, 209];
        for (int n = 1; n <= 6; n++)
            if (runs0[n] < lo[n] || runs0[n] > hi[n] || runs1[n] < lo[n] || runs1[n] > hi[n]) return false;
        return true;

        static bool Count(int bit, int len, Span<int> r0, Span<int> r1)
        {
            if (len >= 26) return false; // long run
            (bit == 0 ? r0 : r1)[Math.Min(len, 6)]++;
            return true;
        }
    }
}

/// <summary>
/// Finds folders that a cloud service mirrors. Shredding a local copy there does not remove the
/// provider's online recycle bin or version history, so the app warns about it.
/// </summary>
public static class SyncFolders
{
    public sealed record SyncFolder(string Provider, string Path);

    public static List<SyncFolder> Detect()
    {
        var found = new List<SyncFolder>();
        try
        {
            if (OperatingSystem.IsWindows()) DetectWindows(found);
            else DetectUnix(found);
        }
        catch { }
        return found
            .Where(f => Directory.Exists(f.Path))
            .GroupBy(f => System.IO.Path.TrimEndingDirectorySeparator(f.Path), OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .Select(g => g.First())
            .ToList();
    }

    /// <summary>The sync folder that contains <paramref name="path"/>, if any.</summary>
    public static SyncFolder? Containing(string path, IEnumerable<SyncFolder> folders)
    {
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (var f in folders)
        {
            string root = System.IO.Path.TrimEndingDirectorySeparator(f.Path);
            // A drive root such as "G:\" keeps its separator after trimming.
            string prefix = System.IO.Path.EndsInDirectorySeparator(root) ? root : root + System.IO.Path.DirectorySeparatorChar;
            if (path.Equals(root, cmp) || path.StartsWith(prefix, cmp)) return f;
        }
        return null;
    }

    [SupportedOSPlatform("windows")]
    private static void DetectWindows(List<SyncFolder> found)
    {
        // Every Cloud Files provider (OneDrive, Proton Drive, iCloud, Dropbox, Google Drive, Box…) registers here.
        string sid = WindowsIdentity.GetCurrent().User?.Value ?? "";
        using (var manager = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager"))
        {
            foreach (var name in manager?.GetSubKeyNames() ?? [])
            {
                using var key = manager!.OpenSubKey(name);
                using var roots = key?.OpenSubKey("UserSyncRoots");
                if (roots?.GetValue(sid) is not string root) continue;
                string provider = key!.GetValue("DisplayNameResource") is string d && !d.StartsWith('@') ? d : name.Split('!')[0];
                found.Add(new SyncFolder(provider, root));
            }
        }
        foreach (var env in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
            if (Environment.GetEnvironmentVariable(env) is { Length: > 0 } p) found.Add(new SyncFolder("OneDrive", p));
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        AddDropbox(found, System.IO.Path.Combine(appData, "Dropbox", "info.json"));
        AddDropbox(found, System.IO.Path.Combine(local, "Dropbox", "info.json"));
        AddNextcloud(found, System.IO.Path.Combine(appData, "Nextcloud", "nextcloud.cfg"));
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        found.Add(new SyncFolder("iCloud Drive", System.IO.Path.Combine(home, "iCloudDrive")));
    }

    private static void DetectUnix(List<SyncFolder> found)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        AddDropbox(found, System.IO.Path.Combine(home, ".dropbox", "info.json"));
        AddNextcloud(found, System.IO.Path.Combine(home, ".config", "Nextcloud", "nextcloud.cfg"));
        foreach (var (provider, dir) in new[] { ("Dropbox", "Dropbox"), ("Nextcloud", "Nextcloud"), ("ownCloud", "ownCloud"), ("MEGA", "MEGA"), ("pCloud", "pCloudDrive"), ("Proton Drive", "Proton Drive") })
            found.Add(new SyncFolder(provider, System.IO.Path.Combine(home, dir)));
    }

    private static void AddDropbox(List<SyncFolder> found, string infoJson)
    {
        try
        {
            if (!File.Exists(infoJson)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(infoJson));
            foreach (var account in doc.RootElement.EnumerateObject())
                if (account.Value.ValueKind == JsonValueKind.Object && account.Value.TryGetProperty("path", out var p) && p.GetString() is { Length: > 0 } path)
                    found.Add(new SyncFolder("Dropbox", path));
        }
        catch { }
    }

    private static void AddNextcloud(List<SyncFolder> found, string cfg)
    {
        try
        {
            if (!File.Exists(cfg)) return;
            foreach (var line in File.ReadLines(cfg))
            {
                int i = line.IndexOf("localPath=", StringComparison.Ordinal);
                if (i >= 0) found.Add(new SyncFolder("Nextcloud", line[(i + "localPath=".Length)..].Trim().Replace('/', System.IO.Path.DirectorySeparatorChar)));
            }
        }
        catch { }
    }
}
