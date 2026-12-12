using Obliterator.Cli.Terminal;
using Obliterator.Cli.UI;
using Obliterator.Core;

namespace Obliterator.Cli.Services;

/// <summary>
/// What a shred will touch, worked out before anything is changed: the targets with their sizes, and anything
/// that stops the run (paths that don't exist or are protected). Shared by the shred command and the shell.
/// </summary>
internal sealed class ShredPlan
{
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public sealed record Item(string Path, bool IsDirectory, bool IsLink, long Bytes, int Files);

    public List<Item> Items { get; } = new();
    public List<string> Missing { get; } = new();
    public List<(string Path, string Reason)> Refused { get; } = new();
    public long Bytes => Items.Sum(i => i.Bytes);
    public int Files => Items.Sum(i => i.Files);

    /// <summary>
    /// Resolves and measures <paramref name="paths"/>. A folder and something inside it are shredded once, as
    /// the folder. Measuring a large tree can take a while, so it stops early when <paramref name="ct"/> fires.
    /// </summary>
    public static ShredPlan Build(IEnumerable<string> paths, CancellationToken ct = default)
    {
        var plan = new ShredPlan();
        var targets = new List<string>();
        var seen = new HashSet<string>(PathComparer);
        foreach (var raw in paths)
        {
            string full;
            try { full = PathGuard.Normalize(PathArgs.ExpandHome(raw)); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
            {
                plan.Refused.Add((raw, "Not a valid path."));
                continue;
            }
            if (!seen.Add(full)) continue;
            if (!Exists(full)) { plan.Missing.Add(full); continue; }
            if (PathGuard.GetProtectionReason(full) is { } reason) { plan.Refused.Add((full, reason)); continue; }
            targets.Add(full);
        }

        // Drop anything inside another target (walking up each path keeps this linear for long wildcard lists).
        var all = new HashSet<string>(targets, PathComparer);
        targets = targets.Where(t => !Ancestors(t).Any(all.Contains)).ToList();
        foreach (var target in targets)
        {
            ct.ThrowIfCancellationRequested();
            plan.Items.Add(Measure(target, ct));
        }
        return plan;
    }

    private static IEnumerable<string> Ancestors(string path)
    {
        for (string? dir = Path.GetDirectoryName(path); dir is not null; dir = Path.GetDirectoryName(dir)) yield return dir;
    }

    /// <summary>True for anything at the path, including a link whose target is gone.</summary>
    private static bool Exists(string path)
    {
        try { return File.Exists(path) || Directory.Exists(path) || new FileInfo(path).LinkTarget is not null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; } // let the engine report it
    }

    private static Item Measure(string path, CancellationToken ct)
    {
        var info = Directory.Exists(path) ? (FileSystemInfo)new DirectoryInfo(path) : new FileInfo(path);
        // A link is only ever unlinked, never followed.
        if (info.LinkTarget is not null) return new Item(path, info is DirectoryInfo, true, 0, 1);
        if (info is FileInfo file) return new Item(path, false, false, file.Exists ? file.Length : 0, 1);

        long bytes = 0;
        int files = 0, visited = 0;
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0, RecurseSubdirectories = false };
        var stack = new Stack<DirectoryInfo>();
        stack.Push((DirectoryInfo)info);
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            IEnumerable<FileSystemInfo> entries;
            try { entries = dir.EnumerateFileSystemInfos("*", options); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            try
            {
                foreach (var entry in entries)
                {
                    if (++visited % 512 == 0) ct.ThrowIfCancellationRequested();
                    if (entry.LinkTarget is not null) { files++; continue; }
                    if (entry is DirectoryInfo sub) stack.Push(sub);
                    else if (entry is FileInfo f) { files++; bytes += f.Length; }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return new Item(path, true, false, bytes, files);
    }

    /// <summary>Things worth knowing before shredding these targets: flash storage and cloud-synced folders.</summary>
    public List<string> Warnings()
    {
        var warnings = new List<string>();
        if (Items.Any(i => Volumes.MediaOf(i.Path) == StorageMedia.SolidState))
            warnings.Add("On an SSD or flash drive, overwriting can't reach copies the drive keeps internally. Full-disk encryption is what protects data there.");
        var synced = SyncFolders.Detect();
        foreach (var provider in Items.Select(i => SyncFolders.Containing(i.Path, synced)).OfType<SyncFolders.SyncFolder>().DistinctBy(f => f.Provider))
            warnings.Add($"{Text.Safe(provider.Provider)} syncs {Text.Safe(SystemInfo.ShortenHome(provider.Path))}: its online copy, recycle bin and version history are not affected.");
        return warnings;
    }

    /// <summary>The summary shown before asking to go ahead.</summary>
    public List<string> Preview(ShredOptions options, EngineBenchmark? bench, int width, int maxItems = 10)
    {
        var g = Theme.G;
        var lines = new List<string>
        {
            "  " + Theme.Title("Shred " + Format.Count(Items.Count, "item")) + Theme.Dim($"  {Format.Count(Files, "file")} {g.Dot} {Format.Bytes(Bytes)}"),
        };
        var table = new Table().Add("Path", flex: true, path: true).Add("Size", right: true).Add("");
        foreach (var item in Items.Take(maxItems))
        {
            string shown = Text.Safe(SystemInfo.ShortenHome(item.Path)) + (item.IsDirectory && !item.IsLink ? Path.DirectorySeparatorChar.ToString() : "");
            string detail = item.IsLink ? "link" : item.IsDirectory ? Format.Count(item.Files, "file") : "";
            table.Row(shown, item.IsLink ? "" : Format.Bytes(item.Bytes), detail);
        }
        foreach (var row in table.Render(width, "    ", header: false))
            lines.Add(row);
        if (Items.Count > maxItems) lines.Add("    " + Theme.Dim($"{g.Ellipsis} and {Items.Count - maxItems} more"));
        lines.Add("");

        var m = options.Method;
        string passes = Format.Count(WipeMethods.PassCountFor(m, options.ZeroFinish), "pass", "passes");
        lines.Add("  " + Theme.Bold("Level".PadRight(7)) + $"{m.Level} {g.Dot} {m.LevelName} {Theme.Dim($"({m.Name}, {passes}{(options.Verify ? ", verified" : "")})")}");
        if (Levels.Estimate(Bytes, m, options.ZeroFinish, options.Verify, bench) is { } time)
            lines.Add("  " + Theme.Bold("Time".PadRight(7)) + time);
        foreach (var warning in Warnings())
            foreach (var (line, i) in Text.Wrap(warning, Math.Max(20, width - 6)).Select((l, i) => (l, i)))
                lines.Add("  " + (i == 0 ? Theme.WarnMark : " ") + " " + Theme.Dim(line));
        return lines;
    }

    /// <summary>The plan as JSON for --dry-run --json.</summary>
    public void WriteJson(System.Text.Json.Utf8JsonWriter w, ShredOptions options)
    {
        w.WriteStartObject();
        w.WriteBoolean("dryRun", true);
        w.WriteString("method", options.Method.Id);
        w.WriteNumber("files", Files);
        w.WriteNumber("bytes", Bytes);
        w.WriteStartArray("items");
        foreach (var item in Items)
        {
            w.WriteStartObject();
            w.WriteString("path", item.Path);
            w.WriteString("type", item.IsLink ? "link" : item.IsDirectory ? "directory" : "file");
            w.WriteNumber("files", item.Files);
            w.WriteNumber("bytes", item.Bytes);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }
}
