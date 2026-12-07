using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Obliterator.App.Services;
using Obliterator.Core;
using Obliterator.Core.Settings;

namespace Obliterator.App.ViewModels;

public enum ShredStage { Idle, Running, Done }

public sealed partial class ShredViewModel : ObservableObject
{
    private readonly AppServices _services;
    private CancellationTokenSource? _cts;

    public ObservableCollection<QueueItem> Items { get; } = new();
    public List<MethodOption> Methods { get; }
    public ObservableCollection<IssueRow> Issues { get; } = new();
    public ObservableCollection<ActivityRow> Recent { get; } = new();

    /// <summary>Asks the view for confirmation (title, body); returns true to proceed.</summary>
    public Func<string, string, Task<bool>>? ConfirmAsync { get; set; }

    /// <summary>Shows a message with a single OK button (title, body).</summary>
    public Func<string, string, Task>? InfoAsync { get; set; }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsIdle), nameof(IsRunning), nameof(IsDone))]
    private ShredStage _stage = ShredStage.Idle;

    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _progressTitle = "";
    [ObservableProperty] private string _progressDetail = "";
    [ObservableProperty] private string _resultTitle = "";
    [ObservableProperty] private string _resultDetail = "";
    [ObservableProperty] private bool _resultOk = true;
    [ObservableProperty] private string _totalShredded = "0 B";
    [ObservableProperty] private string _totalFiles = "0";
    [ObservableProperty] private string _totalRuns = "0";

    public bool ZeroFinish
    {
        get => _services.Store.Settings.ZeroFinish;
        set { _services.Store.Update(s => s.ZeroFinish = value); OnPropertyChanged(); UpdateEstimates(); }
    }

    public bool Verify
    {
        get => _services.Store.Settings.Verify;
        set { _services.Store.Update(s => s.Verify = value); OnPropertyChanged(); UpdateEstimates(); }
    }

    /// <summary>Explains where the level time estimates come from.</summary>
    public string EstimateNote => _services.Benchmark is { } b
        ? $"Times measured on this PC: {Format.Rate(b.DiskWriteBytesPerSecond)} write-through, CSPRNG {Format.Rate(b.RandomBytesPerSecond)}."
        : "Times are relative until the first speed measurement.";

    /// <summary>Set when queued items live in a cloud-synced folder, whose provider keeps its own copies.</summary>
    public string SyncWarning
    {
        get
        {
            var hits = Items
                .Select(i => SyncFolders.Containing(i.Path, _services.SyncFolders))
                .Where(f => f is not null).Select(f => f!.Provider).Distinct().ToList();
            if (hits.Count == 0) return "";
            string where = string.Join(" and ", hits);
            return $"Some items are in a {where} folder. Shredding removes them from this PC, but {where} keeps its own " +
                   "copies (online recycle bin, version history) — delete those on the provider's website too.";
        }
    }
    public bool HasSyncWarning => SyncWarning.Length > 0;

    private void UpdateEstimates()
    {
        long bytes = Items.Sum(i => i.Bytes);
        var s = _services.Store.Settings;
        foreach (var m in Methods) m.UpdateEstimate(bytes, s.ZeroFinish, s.Verify, _services.Benchmark);
        OnPropertyChanged(nameof(EstimateNote));
    }

    public bool IsIdle => Stage == ShredStage.Idle;
    public bool IsRunning => Stage == ShredStage.Running;
    public bool IsDone => Stage == ShredStage.Done;
    public bool HasItems => Items.Count > 0;
    public bool IsEmpty => Items.Count == 0;
    public bool HasIssues => Issues.Count > 0;
    public bool HasRecent => Recent.Count > 0;
    public string QueueSummary
    {
        get
        {
            long bytes = Items.Sum(i => i.Bytes);
            int files = Items.Sum(i => i.IsFolder ? i.Files : 1);
            return $"{Format.Count(files, "file")} · {Format.Bytes(bytes)}";
        }
    }
    public string ShredButtonText => Items.Count == 0 ? "Shred" : $"Shred {Format.Count(Items.Count, "item")}";
    public MethodOption SelectedMethod => Methods.FirstOrDefault(m => m.IsSelected) ?? Methods[0];

    internal ShredViewModel(AppServices services)
    {
        _services = services;
        Methods = MethodOption.CreateAll(services.Store.Settings.MethodId);
        foreach (var m in Methods)
            m.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(MethodOption.IsSelected) && m.IsSelected)
                    _services.Store.Update(s => s.MethodId = m.Id);
            };
        Items.CollectionChanged += (_, _) =>
        {
            Notify(nameof(HasItems), nameof(IsEmpty), nameof(QueueSummary), nameof(ShredButtonText), nameof(SyncWarning), nameof(HasSyncWarning));
            UpdateEstimates();
        };
        Issues.CollectionChanged += (_, _) => Notify(nameof(HasIssues));
        Recent.CollectionChanged += (_, _) => Notify(nameof(HasRecent));
        services.HealthChanged += () => Avalonia.Threading.Dispatcher.UIThread.Post(UpdateEstimates);
        RefreshStats();
        UpdateEstimates();
    }

    private void Notify(params string[] names)
    {
        foreach (var n in names) OnPropertyChanged(n);
    }

    public void SyncMethodFromSettings()
    {
        var id = WipeMethods.FromId(_services.Store.Settings.MethodId).Id;
        foreach (var m in Methods) m.IsSelected = m.Id == id;
        OnPropertyChanged(nameof(ZeroFinish));
        OnPropertyChanged(nameof(Verify));
        UpdateEstimates();
    }

    public void RefreshStats()
    {
        _services.Store.ReloadActivity();
        var a = _services.Store.Activity;
        TotalShredded = Format.Bytes(a.TotalBytes);
        TotalFiles = a.TotalFiles.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
        TotalRuns = a.TotalRuns.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
        Recent.Clear();
        foreach (var e in a.Recent.Take(6))
            Recent.Add(new ActivityRow
            {
                Title = $"{Format.Count(e.Files, "item")} · {Format.Bytes(e.Bytes)}",
                Detail = $"{e.Source} · {e.Method}" + (e.Errors > 0 ? $" · {Format.Count(e.Errors, "problem")}" : ""),
                When = Format.Ago(e.WhenUtc),
                HasErrors = e.Errors > 0,
            });
    }

    public async Task AddPathsAsync(IEnumerable<string> paths)
    {
        if (IsDone) Reset();
        var cmp = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var existing = new HashSet<string>(Items.Select(i => i.Path), cmp);
        foreach (var raw in paths)
        {
            string path;
            try { path = PathGuard.Normalize(raw); } catch { continue; }
            if (!existing.Add(path)) continue;
            bool isDir = Directory.Exists(path);
            if (!isDir && !File.Exists(path)) continue;
            var (bytes, files) = await Task.Run(() => Shredder.Measure([path]));
            // Another drop may have queued the same path while this one was being measured.
            if (Items.Any(i => cmp.Equals(i.Path, path))) continue;
            Items.Add(new QueueItem
            {
                Path = path,
                Name = System.IO.Path.GetFileName(path) is { Length: > 0 } n ? n : path,
                Location = System.IO.Path.GetDirectoryName(path) ?? "",
                IsFolder = isDir, Bytes = bytes, Files = files,
            });
        }
    }

    [RelayCommand]
    private void Remove(QueueItem item) => Items.Remove(item);

    [RelayCommand]
    private void Clear() => Items.Clear();

    [RelayCommand]
    private void Reset()
    {
        Stage = ShredStage.Idle;
        Issues.Clear();
        Progress = 0;
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    [RelayCommand]
    private async Task ShredAsync()
    {
        if (Items.Count == 0 || IsRunning) return;
        var settings = _services.Store.Settings;
        var method = SelectedMethod.Method;
        var paths = Items.Select(i => i.Path).ToList();

        // Protected paths are refused up front with a clear message instead of an error list.
        var blocked = paths.Select(p => (p, reason: PathGuard.GetProtectionReason(p))).Where(x => x.reason is not null).ToList();
        if (blocked.Count > 0)
        {
            if (InfoAsync is not null)
                await InfoAsync("Can't shred this", blocked[0].reason! + "\n\nRemove it from the list to continue.");
            return;
        }

        if (settings.ConfirmBeforeShred && ConfirmAsync is not null)
        {
            bool ok = await ConfirmAsync(
                $"Shred {Format.Count(Items.Count, "item")}?",
                $"{QueueSummary} will be overwritten with {method.Name} ({method.ShortName}) and deleted. This can't be undone.");
            if (!ok) return;
        }

        Stage = ShredStage.Running;
        Issues.Clear();
        Progress = 0;
        ProgressTitle = "Preparing…";
        ProgressDetail = "";
        _cts = new CancellationTokenSource();
        _services.BeginOperation();
        try
        {
            var progress = new Progress<ShredProgress>(p =>
            {
                Progress = p.Fraction * 100;
                ProgressTitle = $"Shredding · {p.Fraction:P0}";
                ProgressDetail = $"{p.ItemsDone} of {p.ItemsTotal} items" + (p.BytesPerSecond > 0 ? $" · {Format.Rate(p.BytesPerSecond)}" : "");
            });
            var options = settings.ToShredOptions() with { Method = method };
            var report = await new Shredder().ShredAsync(paths, options, progress, _cts.Token);

            _services.Store.Record(new ActivityEntry
            {
                WhenUtc = DateTime.UtcNow, Source = "Manual", Method = method.Name,
                Files = report.FilesShredded + report.FilesDeletedOnly, Bytes = report.BytesShredded,
                Errors = report.ErrorCount, Seconds = report.Elapsed.TotalSeconds,
            });

            foreach (var i in report.Issues.Take(200))
                Issues.Add(new IssueRow { Name = i.Path, Message = i.Message, IsError = i.Kind == IssueKind.Error });

            ResultOk = report.Success;
            ResultTitle = report.Cancelled ? "Stopped" : report.ErrorCount == 0 ? "Gone for good." : "Finished with problems";
            ResultDetail = $"{Format.Count(report.FilesShredded, "file")} shredded · {Format.Bytes(report.BytesShredded)} · {Format.Duration(report.Elapsed)}"
                           + (report.ErrorCount > 0 ? $" · {Format.Count(report.ErrorCount, "item")} could not be shredded" : "");

            // Keep failed items queued so the user can retry; drop everything that's gone.
            foreach (var item in Items.ToList())
                if (!File.Exists(item.Path) && !Directory.Exists(item.Path)) Items.Remove(item);
        }
        catch (Exception ex)
        {
            ResultOk = false;
            ResultTitle = "Something went wrong";
            ResultDetail = ex.Message;
        }
        finally
        {
            _services.EndOperation();
            Stage = ShredStage.Done;
            RefreshStats();
        }
    }
}
