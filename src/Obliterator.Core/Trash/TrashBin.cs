namespace Obliterator.Core.Trash;

/// <summary>One item in the system trash / recycle bin.</summary>
/// <param name="DataPath">The actual content (file or folder) inside the bin.</param>
/// <param name="MetadataPath">The record describing it ($I file / .trashinfo). It contains the original path, so it is shredded too.</param>
public sealed record TrashItem(string DataPath, string? MetadataPath, string? OriginalPath, DateTime? DeletedAtUtc, long Size);

public abstract class TrashBin
{
    public static TrashBin ForCurrentPlatform() =>
        OperatingSystem.IsWindows() ? new WindowsRecycleBin() : new FreedesktopTrash();

    /// <summary>The directories that hold trashed content; watched for "shred on delete".</summary>
    public abstract IReadOnlyList<string> GetDataDirectories();

    public abstract IReadOnlyList<TrashItem> GetItems();

    /// <summary>Resolves the bin item for a newly created content entry (for the watcher).</summary>
    public abstract TrashItem? ResolveItem(string dataPath);

    /// <summary>Lets the desktop shell know the bin changed so icons refresh.</summary>
    public virtual void NotifyChanged() { }

    /// <summary>Securely destroys the given items (content first, then their metadata records).</summary>
    public async Task<ShredReport> ShredAsync(IReadOnlyList<TrashItem> items, ShredOptions options,
        IProgress<ShredProgress>? progress = null, CancellationToken ct = default)
    {
        var trusted = options with { TrustedSource = true };
        var shredder = new Shredder();
        var report = await shredder.ShredAsync(items.Select(i => i.DataPath), trusted, progress, ct).ConfigureAwait(false);

        // Metadata second, for the items whose content is gone. An item whose content is still there (it
        // failed, or a cancel came first) keeps its record, so it stays visible and restorable. The records
        // hold the original paths and are tiny, so they are shredded even after a cancel.
        var removed = items.Where(i => !EntryExists(i.DataPath)).ToList();
        var meta = removed
            .Where(i => i.MetadataPath is not null && File.Exists(i.MetadataPath))
            .Select(i => i.MetadataPath!)
            .ToList();
        if (meta.Count > 0)
        {
            var metaReport = await shredder.ShredAsync(meta, trusted with { Verify = false }, null, CancellationToken.None).ConfigureAwait(false);
            // Count only the user's items, not the bookkeeping records.
            foreach (var issue in metaReport.Issues) report.Add(issue.Path, issue.Message, issue.Kind);
        }
        if (removed.Count > 0) OnItemsRemoved(removed);
        NotifyChanged();
        return report;
    }

    /// <summary>True if anything, including a dangling link, is still at <paramref name="path"/>.</summary>
    private static bool EntryExists(string path)
    {
        try { return File.Exists(path) || Directory.Exists(path) || new FileInfo(path).LinkTarget is not null; }
        catch { return true; }
    }

    protected virtual void OnItemsRemoved(IReadOnlyList<TrashItem> items) { }

    protected static readonly StringComparison PathCmp =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    protected static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    protected static long SizeOf(string path)
    {
        try
        {
            if (File.Exists(path)) return new FileInfo(path).Length;
            if (Directory.Exists(path)) return Shredder.Measure([path]).Bytes;
        }
        catch { }
        return 0;
    }
}
