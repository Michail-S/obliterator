using System.Diagnostics;
using Obliterator.Core.Native;

namespace Obliterator.Core;

/// <summary>Plans and executes the secure deletion of files and folder trees.</summary>
public sealed class Shredder
{
    private sealed record FileJob(string Path, long Length, int ClusterSize, long Planned);

    private sealed class Plan
    {
        public readonly List<FileJob> Files = new();
        public readonly List<string> Links = new();
        public readonly List<string> Directories = new(); // post-order: children before parents

        /// <summary>Every entry already planned, so overlapping inputs (a folder and something inside it) are handled once.</summary>
        public readonly HashSet<string> Seen = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    }

    private static readonly EnumerationOptions EnumOptions = new()
    {
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
        RecurseSubdirectories = false,
        ReturnSpecialDirectories = false,
    };

    public Task<ShredReport> ShredAsync(IEnumerable<string> paths, ShredOptions options,
        IProgress<ShredProgress>? progress = null, CancellationToken ct = default)
        => Task.Run(() => Shred(paths.ToList(), options, progress, ct), CancellationToken.None);

    /// <summary>Total bytes in the given paths (for previews). Does not follow links.</summary>
    public static (long Bytes, int Files) Measure(IEnumerable<string> paths)
    {
        long bytes = 0; int files = 0;
        var stack = new Stack<FileSystemInfo>();
        foreach (var p in paths)
        {
            if (Directory.Exists(p)) stack.Push(new DirectoryInfo(p));
            else if (File.Exists(p)) stack.Push(new FileInfo(p));
        }
        while (stack.Count > 0)
        {
            var item = stack.Pop();
            try
            {
                if (FileWiper.IsLink(item)) { files++; continue; }
                if (item is FileInfo f) { bytes += f.Length; files++; }
                else if (item is DirectoryInfo d)
                    foreach (var c in d.EnumerateFileSystemInfos("*", EnumOptions)) stack.Push(c);
            }
            catch { /* inaccessible: reported during the real run */ }
        }
        return (bytes, files);
    }

    private ShredReport Shred(List<string> inputs, ShredOptions options, IProgress<ShredProgress>? progress, CancellationToken ct)
    {
        var report = new ShredReport();
        var sw = Stopwatch.StartNew();
        var plan = new Plan();
        var clusterCache = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (string raw in inputs.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct())
        {
            string path;
            try { path = PathGuard.Normalize(raw); }
            catch (Exception ex) { report.Add(raw, "Invalid path: " + ex.Message); continue; }

            if (!options.TrustedSource && PathGuard.GetProtectionReason(path) is { } reason)
            {
                report.Add(path, reason);
                continue;
            }
            try { PlanEntry(path, plan, options, report, clusterCache, ct); }
            catch (OperationCanceledException) { report.Cancelled = true; report.Elapsed = sw.Elapsed; return report; }
        }

        long total = plan.Files.Sum(f => f.Planned);
        // Links and folders are only visited when removing, so they only count then.
        int itemsTotal = plan.Files.Count + (options.DeleteAfterWipe ? plan.Links.Count + plan.Directories.Count : 0);
        long done = 0;
        int itemsDone = 0;
        long lastReport = 0;
        string? current = null;

        void Report(bool force = false)
        {
            if (progress is null) return;
            long now = sw.ElapsedMilliseconds;
            if (!force && now - Interlocked.Read(ref lastReport) < 80) return;
            Interlocked.Exchange(ref lastReport, now);
            long d = Interlocked.Read(ref done);
            double rate = sw.Elapsed.TotalSeconds > 0.2 ? d / sw.Elapsed.TotalSeconds : 0;
            progress.Report(new ShredProgress(d, total, Volatile.Read(ref itemsDone), itemsTotal, current, rate));
        }

        void RunFile(FileJob job, CancellationToken token)
        {
            current = Path.GetFileName(job.Path);
            long written = 0;
            try
            {
                FileWiper.ShredFile(job.Path, options, job.ClusterSize, report, n =>
                {
                    written += n;
                    Interlocked.Add(ref done, n);
                    Report();
                }, token);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                report.Add(job.Path, Describe(ex));
            }
            finally
            {
                // Count the unwritten remainder of a file that failed part-way, so the byte total still adds up.
                if (written < job.Planned) Interlocked.Add(ref done, job.Planned - written);
                Interlocked.Increment(ref itemsDone);
                Report();
            }
        }

        try
        {
            // Many small files: parallel (latency-bound on renames/flushes). Large files: sequential (bandwidth-bound).
            var small = plan.Files.Where(f => f.Length < options.SmallFileThreshold).ToList();
            var large = plan.Files.Where(f => f.Length >= options.SmallFileThreshold).ToList();

            Parallel.ForEach(small, new ParallelOptions { MaxDegreeOfParallelism = options.MaxParallelSmallFiles, CancellationToken = ct },
                job => RunFile(job, ct));
            foreach (var job in large)
            {
                ct.ThrowIfCancellationRequested();
                RunFile(job, ct);
            }

            if (options.DeleteAfterWipe)
            {
                foreach (var link in plan.Links)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        // Removing a link never touches its target. On Windows a link to a folder is removed
                        // as a folder (non-recursive); on Linux unlink() removes any symlink.
                        if (OperatingSystem.IsWindows() && File.GetAttributes(link).HasFlag(FileAttributes.Directory)) Directory.Delete(link, false);
                        else File.Delete(link);
                        Interlocked.Increment(ref report.FilesDeletedOnly);
                    }
                    catch (Exception ex) { report.Add(link, Describe(ex)); }
                    Interlocked.Increment(ref itemsDone);
                }

                foreach (var dir in plan.Directories)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        if (Directory.EnumerateFileSystemEntries(dir).Any())
                        {
                            report.Add(dir, "Folder was kept because some items inside it could not be shredded.", IssueKind.Warning);
                        }
                        else
                        {
                            var di = new DirectoryInfo(dir);
                            FileWiper.ClearReadOnly(di);
                            string final = FileWiper.ObfuscateName(dir, options.RenamePasses, isDirectory: true, report);
                            FileWiper.DeleteWithRetry(() => Directory.Delete(final, false), ct);
                            Interlocked.Increment(ref report.DirectoriesRemoved);
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { report.Add(dir, Describe(ex)); }
                    Interlocked.Increment(ref itemsDone);
                }
            }
        }
        catch (OperationCanceledException)
        {
            report.Cancelled = true;
        }

        Report(force: true);
        report.Elapsed = sw.Elapsed;
        return report;
    }

    private static void PlanEntry(string root, Plan plan, ShredOptions options, ShredReport report,
        Dictionary<string, int> clusterCache, CancellationToken ct)
    {
        FileSystemInfo rootInfo = Directory.Exists(root) ? new DirectoryInfo(root) : new FileInfo(root);
        if (!rootInfo.Exists && rootInfo.LinkTarget is null)
        {
            report.Add(root, "Not found.");
            return;
        }

        // Iterative post-order walk; links are recorded but never descended into.
        var stack = new Stack<(FileSystemInfo Info, bool Expanded)>();
        stack.Push((rootInfo, false));
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (info, expanded) = stack.Pop();
            if (!expanded && !plan.Seen.Add(info.FullName)) continue;
            try
            {
                if (FileWiper.IsLink(info))
                {
                    plan.Links.Add(info.FullName);
                    continue;
                }
                if (info is DirectoryInfo dir)
                {
                    if (expanded) { plan.Directories.Add(dir.FullName); continue; }
                    stack.Push((dir, true));
                    foreach (var child in dir.EnumerateFileSystemInfos("*", EnumOptions))
                        stack.Push((child, false));
                }
                else if (info is FileInfo file)
                {
                    int cluster = ClusterSizeFor(file.FullName, clusterCache);
                    long len = file.Length;
                    plan.Files.Add(new FileJob(file.FullName, len, cluster,
                        Math.Max(1, FileWiper.PlannedBytes(len, cluster, options))));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                report.Add(info.FullName, Describe(ex));
            }
        }
    }

    private static int ClusterSizeFor(string path, Dictionary<string, int> cache)
    {
        if (!OperatingSystem.IsWindows()) return 4096;
        string root = Path.GetPathRoot(path) ?? "";
        if (!cache.TryGetValue(root, out int size))
        {
            size = WinNative.GetClusterSize(path);
            cache[root] = size;
        }
        return size;
    }

    internal static string Describe(Exception ex) => ex switch
    {
        ShredException se => se.Message,
        UnauthorizedAccessException => "Access denied.",
        FileNotFoundException or DirectoryNotFoundException => "No longer exists.",
        IOException io when FileWiper.IsSharingViolation(io) => "In use by another program.",
        _ => ex.Message,
    };
}
