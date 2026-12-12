using System.Globalization;
using Obliterator.Core.Native;

namespace Obliterator.Core.Trash;

/// <summary>
/// freedesktop.org Trash specification: $XDG_DATA_HOME/Trash plus per-mount
/// $topdir/.Trash/$uid and $topdir/.Trash-$uid directories.
/// </summary>
public sealed class FreedesktopTrash : TrashBin
{
    private readonly List<string>? _explicitRoots;

    public FreedesktopTrash(IEnumerable<string>? trashRoots = null) => _explicitRoots = trashRoots?.ToList();

    /// <summary>Trash roots (each containing files/ and info/).</summary>
    public IReadOnlyList<string> GetTrashRoots()
    {
        if (_explicitRoots is not null) return _explicitRoots;
        var roots = new List<string>();
        string dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } x
            ? x : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        roots.Add(Path.Combine(dataHome, "Trash"));

        if (!OperatingSystem.IsWindows())
        {
            string uid;
            try { uid = UnixNative.GetUid().ToString(CultureInfo.InvariantCulture); } catch { uid = ""; }
            if (uid.Length > 0)
            {
                foreach (var (mount, fsType) in ReadMountPoints())
                {
                    if (!IsRemote(fsType))
                    {
                        AddMountTrash(roots, mount, uid);
                        continue;
                    }
                    // A dead NFS server or a hung FUSE daemon blocks every stat() on its mount, uninterruptibly.
                    // Probe on another thread and skip the mount when it doesn't answer, instead of hanging.
                    var found = new List<string>();
                    var probe = Task.Run(() => AddMountTrash(found, mount, uid));
                    if (probe.Wait(RemoteProbeTimeout)) roots.AddRange(found);
                }
            }
        }
        return roots.Distinct().Where(r => Directory.Exists(Path.Combine(r, "files"))).ToList();
    }

    /// <summary>
    /// Adds a per-mount trash directory unless it, or its files/ or info/ folder, is a symlink. These live on
    /// volumes other users may be able to write to, and a planted link would point the shredder at
    /// arbitrary folders.
    /// </summary>
    private static void AddIfNotLinked(List<string> roots, string trashDir)
    {
        try
        {
            foreach (var path in new[] { trashDir, Path.Combine(trashDir, "files"), Path.Combine(trashDir, "info") })
                if (Directory.Exists(path) && new DirectoryInfo(path).LinkTarget is not null) return;
            roots.Add(trashDir);
        }
        catch { }
    }

    private static readonly TimeSpan RemoteProbeTimeout = TimeSpan.FromSeconds(2);

    private static readonly HashSet<string> RemoteFileSystems = new(StringComparer.Ordinal)
    {
        "nfs", "nfs4", "cifs", "smb3", "smbfs", "ncpfs", "afs", "ceph", "glusterfs", "lustre", "gpfs", "9p", "davfs", "fuse",
    };

    /// <summary>Network and FUSE file systems, whose mounts can stop answering.</summary>
    internal static bool IsRemote(string fsType) =>
        RemoteFileSystems.Contains(fsType) || fsType.StartsWith("fuse.", StringComparison.Ordinal);

    private static void AddMountTrash(List<string> roots, string mount, string uid)
    {
        string shared = Path.Combine(mount, ".Trash");
        // Spec: $topdir/.Trash must not be a symlink and must have the sticky bit.
        try
        {
            var di = new DirectoryInfo(shared);
            if (di.Exists && di.LinkTarget is null && di.UnixFileMode.HasFlag(UnixFileMode.StickyBit))
                AddIfNotLinked(roots, Path.Combine(shared, uid));
        }
        catch { }
        AddIfNotLinked(roots, Path.Combine(mount, ".Trash-" + uid));
    }

    private static IEnumerable<(string MountPoint, string FsType)> ReadMountPoints()
    {
        string[] lines;
        try { lines = File.ReadAllLines("/proc/self/mounts"); } catch { yield break; }
        string[] skip = ["proc", "sysfs", "devtmpfs", "devpts", "tmpfs", "cgroup", "cgroup2", "securityfs", "pstore",
            "debugfs", "tracefs", "mqueue", "hugetlbfs", "configfs", "fusectl", "bpf", "autofs", "binfmt_misc", "squashfs", "overlay", "nsfs", "efivarfs"];
        foreach (var line in lines)
        {
            var parts = line.Split(' ');
            if (parts.Length < 3 || skip.Contains(parts[2])) continue;
            string mp = parts[1].Replace("\\040", " ").Replace("\\011", "\t").Replace("\\134", "\\");
            if (mp == "/" || mp.StartsWith("/proc") || mp.StartsWith("/sys") || mp.StartsWith("/dev") || mp.StartsWith("/snap")) continue;
            yield return (mp, parts[2]);
        }
    }

    public override IReadOnlyList<string> GetDataDirectories() =>
        GetTrashRoots().Select(r => Path.Combine(r, "files")).ToList();

    public override IReadOnlyList<TrashItem> GetItems()
    {
        var items = new List<TrashItem>();
        foreach (var root in GetTrashRoots())
        {
            string files = Path.Combine(root, "files");
            IEnumerable<string> entries;
            try { entries = Directory.EnumerateFileSystemEntries(files).ToList(); } catch { continue; }
            foreach (var e in entries)
            {
                var item = ResolveItem(e);
                if (item is not null) items.Add(item);
            }
        }
        return items.OrderByDescending(i => i.DeletedAtUtc ?? DateTime.MinValue).ToList();
    }

    public override TrashItem? ResolveItem(string dataPath)
    {
        string filesDir = Path.GetDirectoryName(dataPath)!;
        string root = Path.GetDirectoryName(filesDir)!;
        string info = Path.Combine(root, "info", Path.GetFileName(dataPath) + ".trashinfo");
        string? original = null; DateTime? deleted = null;
        try
        {
            if (File.Exists(info)) TryParseInfo(File.ReadAllText(info), root, out original, out deleted);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Unreadable, or removed meanwhile (e.g. by a run in progress): list the item without its details.
        }
        return new TrashItem(dataPath, File.Exists(info) ? info : null, original, deleted, SizeOf(dataPath));
    }

    public static bool TryParseInfo(string text, string trashRoot, out string? originalPath, out DateTime? deletedUtc)
    {
        originalPath = null; deletedUtc = null;
        bool inSection = false;
        foreach (var rawLine in text.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.StartsWith('[')) { inSection = line == "[Trash Info]"; continue; }
            if (!inSection) continue;
            if (line.StartsWith("Path=", StringComparison.Ordinal))
            {
                string p = Uri.UnescapeDataString(line[5..]);
                // Relative paths are relative to the mount point that holds the trash dir.
                if (!p.StartsWith('/'))
                {
                    string? top = Path.GetDirectoryName(trashRoot);
                    if (top is not null && Path.GetFileName(top) == ".Trash") top = Path.GetDirectoryName(top);
                    if (top is not null) p = Path.Combine(top, p);
                }
                originalPath = p;
            }
            else if (line.StartsWith("DeletionDate=", StringComparison.Ordinal))
            {
                if (DateTime.TryParseExact(line[13..], "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeLocal, out var local))
                    deletedUtc = local.ToUniversalTime();
            }
        }
        return originalPath is not null;
    }

    protected override void OnItemsRemoved(IReadOnlyList<TrashItem> items)
    {
        // directorysizes is a cache of "size mtime percent-encoded-name" lines; drop entries we removed.
        foreach (var group in items.GroupBy(i => Path.GetDirectoryName(Path.GetDirectoryName(i.DataPath)!)!))
        {
            string cache = Path.Combine(group.Key, "directorysizes");
            if (!File.Exists(cache)) continue;
            try
            {
                var removed = group.Select(i => Uri.EscapeDataString(Path.GetFileName(i.DataPath))).ToHashSet();
                var keep = File.ReadAllLines(cache).Where(l =>
                {
                    var parts = l.Split(' ', 3);
                    return parts.Length == 3 && !removed.Contains(parts[2]) && !removed.Contains(Uri.UnescapeDataString(parts[2]));
                }).ToList();
                string tmp = cache + ".obliterator-tmp";
                File.WriteAllLines(tmp, keep);
                File.Move(tmp, cache, overwrite: true);
            }
            catch { /* cache only */ }
        }
    }
}
