using Obliterator.Core;

namespace Obliterator.Cli.Services;

/// <summary>
/// Paths gathered for shredding, in the order they were added. Protected locations are refused, and a folder and
/// something inside it are never both kept: the folder covers it.
/// </summary>
internal sealed class PathQueue
{
    public enum Result { Added, AlreadyQueued, Covered, Refused }

    private static readonly StringComparer Comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly List<string> _items = new();
    private readonly HashSet<string> _set = new(Comparer);

    public IReadOnlyList<string> Items => _items;
    public int Count => _items.Count;

    public bool Contains(string path) => _set.Contains(path);

    /// <summary>Adds a full path. <paramref name="detail"/> is the protection reason, or the queued folder that covers it.</summary>
    public Result Add(string path, out string? detail)
    {
        detail = null;
        if (_set.Contains(path)) return Result.AlreadyQueued;
        try { detail = PathGuard.GetProtectionReason(path); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException) { detail = "That path can't be used."; }
        if (detail is not null) return Result.Refused;
        if (_items.FirstOrDefault(q => PathGuard.IsAncestor(q, path)) is { } outer)
        {
            detail = outer;
            return Result.Covered;
        }
        foreach (var inner in _items.Where(q => PathGuard.IsAncestor(path, q)).ToList()) Remove(inner);
        _items.Add(path);
        _set.Add(path);
        return Result.Added;
    }

    public bool Remove(string path)
    {
        if (!_set.Remove(path)) return false;
        _items.RemoveAll(q => Comparer.Equals(q, path));
        return true;
    }

    public void Clear()
    {
        _items.Clear();
        _set.Clear();
    }

    /// <summary>Drops entries that no longer exist (shredded, or moved away).</summary>
    public int Prune()
    {
        var gone = _items.Where(p => !Exists(p)).ToList();
        foreach (var p in gone) Remove(p);
        return gone.Count;
    }

    private static bool Exists(string path)
    {
        try { return File.Exists(path) || Directory.Exists(path) || new FileInfo(path).LinkTarget is not null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }
}
