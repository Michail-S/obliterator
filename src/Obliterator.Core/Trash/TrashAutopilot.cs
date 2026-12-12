using System.Collections.Concurrent;
using Obliterator.Core.Settings;

namespace Obliterator.Core.Trash;

/// <summary>
/// Background trash automation:
///  * Instant   – watches the bin and shreds anything that lands in it (Delete key ⇒ shred);
///  * OlderThan – shreds items that have been in the bin longer than the configured age;
///  * Interval  – shreds everything in the bin every N minutes/hours/days.
/// A periodic sweep catches events the file watcher missed and newly attached drives.
/// </summary>
public sealed class TrashAutopilot : IDisposable
{
    private readonly TrashBin _bin;
    private readonly SettingsStore _store;
    private readonly Dictionary<string, FileSystemWatcher> _watchers = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTime> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _runLock = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private Timer? _sweepTimer;
    private Timer? _debounceTimer;

    public static readonly TimeSpan Debounce = TimeSpan.FromSeconds(1.5);

    /// <summary>Raised after each automatic run with the report, the number of bin items processed and their total size.</summary>
    public event Action<ShredReport, int /*items*/, long /*bytes*/>? Completed;
    public event Action<bool>? BusyChanged;

    public TrashAutopilot(TrashBin bin, SettingsStore store)
    {
        _bin = bin;
        _store = store;
    }

    public void Start()
    {
        _sweepTimer = new Timer(_ => _ = SweepAsync(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(60));
        _debounceTimer = new Timer(_ => _ = FlushPendingAsync(), null, Timeout.Infinite, Timeout.Infinite);
        RefreshWatchers();
    }

    /// <summary>Call after settings change.</summary>
    public void Reconfigure()
    {
        RefreshWatchers();
        _ = SweepAsync();
    }

    private void RefreshWatchers()
    {
        bool want = _store.Settings.TrashMode == TrashMode.Instant;
        var dirs = want ? _bin.GetDataDirectories().ToHashSet(StringComparer.OrdinalIgnoreCase) : new HashSet<string>();
        lock (_watchers)
        {
            foreach (var key in _watchers.Keys.Where(k => !dirs.Contains(k)).ToList())
            {
                _watchers[key].Dispose();
                _watchers.Remove(key);
            }
            foreach (var dir in dirs.Where(d => !_watchers.ContainsKey(d)))
            {
                try
                {
                    var w = new FileSystemWatcher(dir)
                    {
                        IncludeSubdirectories = false,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                        InternalBufferSize = 64 * 1024,
                    };
                    w.Created += (_, e) => Enqueue(e.FullPath);
                    w.Renamed += (_, e) => Enqueue(e.FullPath);
                    w.Error += (_, _) => _ = SweepAsync();
                    w.EnableRaisingEvents = true;
                    _watchers[dir] = w;
                }
                catch { /* bin may be inaccessible; the sweep still covers it */ }
            }
        }
    }

    private void Enqueue(string path)
    {
        if (_cts.IsCancellationRequested) return;
        string name = Path.GetFileName(path);
        if (OperatingSystem.IsWindows() && !name.StartsWith("$R", StringComparison.OrdinalIgnoreCase)) return;
        if (name.EndsWith(".obliterator-tmp", StringComparison.Ordinal)) return;
        _pending[path] = DateTime.UtcNow;
        // A watcher event can still arrive while Dispose runs; an exception here would be unhandled.
        try { _debounceTimer?.Change(Debounce, Timeout.InfiniteTimeSpan); }
        catch (ObjectDisposedException) { }
    }

    private async Task FlushPendingAsync()
    {
        var paths = _pending.Keys.ToList();
        foreach (var p in paths) _pending.TryRemove(p, out _);
        var items = paths.Where(p => File.Exists(p) || Directory.Exists(p))
            .Select(p => _bin.ResolveItem(p)).Where(i => i is not null).Cast<TrashItem>().ToList();
        if (items.Count > 0) await RunAsync(items).ConfigureAwait(false);
    }

    /// <summary>Applies the configured policy to everything currently in the bin.</summary>
    public async Task SweepAsync()
    {
        if (_cts.IsCancellationRequested) return;
        RefreshWatchers();
        var s = _store.Settings;
        var now = DateTime.UtcNow;
        IReadOnlyList<TrashItem> items;
        switch (s.TrashMode)
        {
            case TrashMode.Instant:
                // Only items trashed after instant mode was switched on; older items are left alone.
                var since = s.InstantModeSinceUtc ?? now;
                items = _bin.GetItems().Where(i => i.DeletedAtUtc is { } d && d >= since.AddSeconds(-5)).ToList();
                break;
            case TrashMode.OlderThan:
                items = OlderThan(_bin.GetItems(), s.TrashSpan(), now).ToList();
                break;
            case TrashMode.Interval:
                if (s.LastIntervalRunUtc is { } last && now - last < s.TrashSpan()) return;
                items = _bin.GetItems();
                _store.Update(x => x.LastIntervalRunUtc = now);
                break;
            default:
                return;
        }
        if (items.Count > 0) await RunAsync(items).ConfigureAwait(false);
    }

    /// <summary>
    /// The items the grace-period mode shreds: those in the bin for at least <paramref name="age"/>. Items
    /// without a deletion date are never due, since their age is unknown.
    /// </summary>
    public static IEnumerable<TrashItem> OlderThan(IEnumerable<TrashItem> items, TimeSpan age, DateTime nowUtc)
    {
        var cutoff = nowUtc - age;
        return items.Where(i => i.DeletedAtUtc is { } d && d <= cutoff);
    }

    private async Task RunAsync(IReadOnlyList<TrashItem> items)
    {
        await _runLock.WaitAsync(_cts.Token).ConfigureAwait(false);
        // Another process (the desktop app and the command-line autopilot can both be running) is working on
        // the bin right now. It handles these items; anything it leaves is picked up by the next sweep.
        if (!TryLockRun(_store.Directory, out var processLock))
        {
            _runLock.Release();
            return;
        }
        using var heldLock = processLock;
        BusyChanged?.Invoke(true);
        try
        {
            // Skip anything that disappeared meanwhile (restored by the user, or handled by another run).
            var live = items.Where(i => File.Exists(i.DataPath) || Directory.Exists(i.DataPath)).ToList();
            if (live.Count == 0) return;
            long bytes = live.Sum(i => Math.Max(0, i.Size));
            var report = await _bin.ShredAsync(live, _store.Settings.ToTrashOptions(), null, _cts.Token).ConfigureAwait(false);
            _store.Record(new ActivityEntry
            {
                WhenUtc = DateTime.UtcNow, Source = "Trash autopilot", Method = _store.Settings.TrashMethod.Name,
                Files = report.FilesShredded + report.FilesDeletedOnly, Bytes = report.BytesShredded,
                Errors = report.ErrorCount, Seconds = report.Elapsed.TotalSeconds,
            });
            Completed?.Invoke(report, live.Count, bytes);
        }
        catch (OperationCanceledException) { }
        finally
        {
            BusyChanged?.Invoke(false);
            _runLock.Release();
        }
    }

    /// <summary>
    /// Takes the per-user lock that serialises autopilot runs across processes. Returns false only when another
    /// process holds it; if the lock file can't be used at all, the run goes ahead unserialised rather than
    /// never. The OS releases the lock when its holder exits, so a crash never leaves the bin locked.
    /// </summary>
    internal static bool TryLockRun(string settingsDirectory, out FileStream? held)
    {
        held = null;
        try
        {
            held = new FileStream(Path.Combine(settingsDirectory, "autopilot.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None, 1, FileOptions.None);
            return true;
        }
        catch (IOException ex) when (FileWiper.IsSharingViolation(ex)) { return false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    public void Dispose()
    {
        _cts.Cancel();
        // Watchers first, so no new event tries to restart the debounce timer after it is gone.
        lock (_watchers)
        {
            foreach (var w in _watchers.Values) w.Dispose();
            _watchers.Clear();
        }
        _sweepTimer?.Dispose();
        _debounceTimer?.Dispose();
    }
}
