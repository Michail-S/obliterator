using System.Buffers.Binary;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using Obliterator.Core.Native;

namespace Obliterator.Core.Trash;

/// <summary>
/// Reads the per-user Recycle Bin folders directly (X:\$Recycle.Bin\&lt;SID&gt;) so the real files
/// can be overwritten — emptying through the shell would only unlink them.
/// </summary>
public sealed class WindowsRecycleBin : TrashBin
{
    private readonly string _sid;

    public WindowsRecycleBin(string? sid = null, IEnumerable<string>? roots = null)
    {
        _sid = sid ?? (OperatingSystem.IsWindows() ? WindowsIdentity.GetCurrent().User?.Value ?? "" : "");
        _roots = roots?.ToList();
    }

    private readonly List<string>? _roots; // test hook: explicit bin directories

    public override IReadOnlyList<string> GetDataDirectories()
    {
        if (_roots is not null) return _roots.Where(Directory.Exists).ToList();
        var list = new List<string>();
        foreach (var drive in SafeDrives())
        {
            string bin = Path.Combine(drive, "$Recycle.Bin", _sid);
            if (Directory.Exists(bin)) list.Add(bin);
        }
        return list;
    }

    private static IEnumerable<string> SafeDrives()
    {
        DriveInfo[] drives;
        try { drives = DriveInfo.GetDrives(); } catch { yield break; }
        foreach (var d in drives)
        {
            bool ok;
            // Type first: IsReady touches the volume, which can stall on a disconnected network drive.
            try { ok = d.DriveType is (DriveType.Fixed or DriveType.Removable) && d.IsReady; } catch { ok = false; }
            if (ok) yield return d.RootDirectory.FullName;
        }
    }

    public override IReadOnlyList<TrashItem> GetItems()
    {
        var items = new List<TrashItem>();
        foreach (var bin in GetDataDirectories())
        {
            IEnumerable<string> entries;
            try { entries = Directory.EnumerateFileSystemEntries(bin, "$R*").ToList(); }
            catch { continue; }
            foreach (var data in entries)
            {
                var item = ResolveItem(data);
                if (item is not null) items.Add(item);
            }
        }
        return items.OrderByDescending(i => i.DeletedAtUtc ?? DateTime.MinValue).ToList();
    }

    public override TrashItem? ResolveItem(string dataPath)
    {
        string name = Path.GetFileName(dataPath);
        if (!name.StartsWith("$R", StringComparison.OrdinalIgnoreCase)) return null;
        string dir = Path.GetDirectoryName(dataPath)!;
        string meta = Path.Combine(dir, "$I" + name[2..]);
        string? original = null;
        DateTime? deleted = null;
        long size = -1;
        if (File.Exists(meta) && TryParseInfo(meta, out var o, out var d, out var s))
        {
            original = o; deleted = d; size = s;
        }
        if (size < 0) size = SizeOf(dataPath);
        return new TrashItem(dataPath, File.Exists(meta) ? meta : null, original, deleted, size);
    }

    /// <summary>Parses a $I record (v1: Vista–8.1, v2: Windows 10+).</summary>
    public static bool TryParseInfo(string metaPath, out string? originalPath, out DateTime? deletedUtc, out long size)
    {
        originalPath = null; deletedUtc = null; size = -1;
        try
        {
            byte[] b = File.ReadAllBytes(metaPath);
            return TryParseInfo(b, out originalPath, out deletedUtc, out size);
        }
        catch { return false; }
    }

    public static bool TryParseInfo(ReadOnlySpan<byte> b, out string? originalPath, out DateTime? deletedUtc, out long size)
    {
        originalPath = null; deletedUtc = null; size = -1;
        if (b.Length < 24) return false;
        long version = BinaryPrimitives.ReadInt64LittleEndian(b);
        size = BinaryPrimitives.ReadInt64LittleEndian(b[8..]);
        long ft = BinaryPrimitives.ReadInt64LittleEndian(b[16..]);
        if (ft > 0) { try { deletedUtc = DateTime.FromFileTimeUtc(ft); } catch { } }
        ReadOnlySpan<byte> nameBytes;
        if (version == 2)
        {
            if (b.Length < 28) return false;
            int chars = BinaryPrimitives.ReadInt32LittleEndian(b[24..]);
            int byteLen = (int)Math.Min(Math.Max(chars, 0) * 2L, b.Length - 28); // long: a corrupt count must not overflow
            nameBytes = b.Slice(28, byteLen);
        }
        else if (version == 1)
        {
            nameBytes = b[24..Math.Min(b.Length, 24 + 520)];
        }
        else return false;
        originalPath = Encoding.Unicode.GetString(nameBytes).TrimEnd('\0');
        int nul = originalPath.IndexOf('\0');
        if (nul >= 0) originalPath = originalPath[..nul];
        return true;
    }

    public override void NotifyChanged()
    {
        if (!OperatingSystem.IsWindows()) return;
        try { Notify(); } catch { }
    }

    [SupportedOSPlatform("windows")]
    private static void Notify() => WinNative.SHUpdateRecycleBinIcon();
}
