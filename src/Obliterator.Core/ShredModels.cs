namespace Obliterator.Core;

public sealed record ShredOptions
{
    public WipeMethod Method { get; init; } = WipeMethods.Default;

    /// <summary>Read the last pass back (bypassing the OS cache) and compare.</summary>
    public bool Verify { get; init; } = true;

    /// <summary>Adds a final pass of zeros to any method, so the overwritten area looks unused.</summary>
    public bool ZeroFinish { get; init; }

    /// <summary>How many times each name is replaced with random characters before deletion.</summary>
    public int RenamePasses { get; init; } = 3;

    /// <summary>When false the content is overwritten but the file is left in place (used by tests and the engine self-test).</summary>
    public bool DeleteAfterWipe { get; init; } = true;

    /// <summary>Test hook: skip the final truncation so tests and the self-test can inspect the overwritten bytes.</summary>
    internal bool SkipTruncateForTests { get; init; }

    /// <summary>Internal: skips the <see cref="PathGuard"/> check for recycle bin / trash items the app enumerated itself.</summary>
    internal bool TrustedSource { get; init; }

    /// <summary>Files below this size are processed in parallel; larger files run one at a time to keep disk access sequential.</summary>
    public long SmallFileThreshold { get; init; } = 4 * 1024 * 1024;

    public int MaxParallelSmallFiles { get; init; } = Math.Clamp(Environment.ProcessorCount, 2, 6);
}

public readonly record struct ShredProgress(
    long BytesDone,
    long BytesTotal,
    int ItemsDone,
    int ItemsTotal,
    string? CurrentItem,
    double BytesPerSecond)
{
    public double Fraction => BytesTotal <= 0 ? (ItemsTotal == 0 ? 0 : (double)ItemsDone / ItemsTotal) : Math.Clamp((double)BytesDone / BytesTotal, 0, 1);
}

public enum IssueKind { Warning, Error }

public sealed record ShredIssue(string Path, string Message, IssueKind Kind);

public sealed class ShredReport
{
    private readonly object _lock = new();
    private readonly List<ShredIssue> _issues = new();

    public int FilesShredded;
    public int FilesDeletedOnly;
    public int DirectoriesRemoved;
    public long BytesShredded;
    public bool Cancelled { get; internal set; }
    public TimeSpan Elapsed { get; internal set; }

    public IReadOnlyList<ShredIssue> Issues { get { lock (_lock) return _issues.ToArray(); } }
    public int ErrorCount { get { lock (_lock) return _issues.Count(i => i.Kind == IssueKind.Error); } }
    public bool Success => !Cancelled && ErrorCount == 0;

    internal void Add(string path, string message, IssueKind kind = IssueKind.Error)
    {
        lock (_lock) _issues.Add(new ShredIssue(path, message, kind));
    }

    internal void Merge(ShredReport other)
    {
        Interlocked.Add(ref FilesShredded, other.FilesShredded);
        Interlocked.Add(ref FilesDeletedOnly, other.FilesDeletedOnly);
        Interlocked.Add(ref DirectoriesRemoved, other.DirectoriesRemoved);
        Interlocked.Add(ref BytesShredded, other.BytesShredded);
        lock (_lock) _issues.AddRange(other.Issues);
        Cancelled |= other.Cancelled;
    }
}

public sealed class ShredException(string message, Exception? inner = null) : Exception(message, inner);
