using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Obliterator.App.Services;
using Obliterator.Core;
using Obliterator.Core.Settings;
using Obliterator.Core.Trash;

namespace Obliterator.App.ViewModels;

public sealed partial class AutopilotViewModel : ObservableObject
{
    private readonly AppServices _services;
    private CancellationTokenSource? _cts;
    private bool _loading;
    private Avalonia.Threading.DispatcherTimer? _saveTimer;

    public Func<string, string, Task<bool>>? ConfirmAsync { get; set; }
    public List<MethodOption> Methods { get; }
    public string[] Units { get; } = ["minutes", "hours", "days"];
    public string BinName { get; } = OperatingSystem.IsWindows() ? "Recycle Bin" : "Trash";

    [ObservableProperty] private string _binSummary = "Checking…";
    [ObservableProperty] private string _binDetail = "";
    [ObservableProperty] private bool _binHasItems;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _status = "";

    [ObservableProperty] private bool _modeOff;
    [ObservableProperty] private bool _modeInstant;
    [ObservableProperty] private bool _modeOlderThan;
    [ObservableProperty] private bool _modeInterval;
    [ObservableProperty] private decimal _amount = 7;
    [ObservableProperty] private int _unitIndex = 2;
    [ObservableProperty] private MethodOption? _trashMethod;

    public bool ShowAmount => ModeOlderThan || ModeInterval;
    public string AmountLabel => ModeInterval ? "Run every" : "Shred items older than";
    public string ModeSummary => ModeInstant
        ? $"Anything you delete is shredded about two seconds after it lands in the {BinName}. Pressing Delete now means gone for good."
        : ModeOlderThan ? $"Items stay restorable for {Amount:0} {Units[UnitIndex]}, then they're shredded automatically."
        : ModeInterval ? $"Everything in the {BinName} is shredded every {Amount:0} {Units[UnitIndex]}."
        : $"The {BinName} behaves normally. You can still shred it by hand here or from the tray.";

    internal AutopilotViewModel(AppServices services)
    {
        _services = services;
        Methods = MethodOption.CreateAll(services.Store.Settings.TrashMethodId);
        LoadFromSettings();
        services.Autopilot.BusyChanged += busy => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (!busy) _ = RefreshAsync();
        });
    }

    public void LoadFromSettings()
    {
        _loading = true;
        var s = _services.Store.Settings;
        ModeOff = s.TrashMode == TrashMode.Off;
        ModeInstant = s.TrashMode == TrashMode.Instant;
        ModeOlderThan = s.TrashMode == TrashMode.OlderThan;
        ModeInterval = s.TrashMode == TrashMode.Interval;
        Amount = Math.Max(1, s.TrashAmount);
        UnitIndex = (int)s.TrashUnit;
        TrashMethod = Methods.FirstOrDefault(m => m.Id == s.TrashMethod.Id) ?? Methods[0];
        _loading = false;
        NotifyMode();
    }

    partial void OnModeOffChanged(bool value) { if (value) Save(); }
    partial void OnModeInstantChanged(bool value) { if (value) Save(); }
    partial void OnModeOlderThanChanged(bool value) { if (value) Save(); }
    partial void OnModeIntervalChanged(bool value) { if (value) Save(); }
    partial void OnAmountChanged(decimal value) => SaveSoon();
    partial void OnUnitIndexChanged(int value) => SaveSoon();
    partial void OnTrashMethodChanged(MethodOption? value) => Save();

    /// <summary>
    /// Applies the age / interval after a short pause. The number box reports every keystroke, so
    /// typing "14" passes through "1"; applied at once, that would make the autopilot shred
    /// everything older than one day before the user finished typing.
    /// </summary>
    private void SaveSoon()
    {
        NotifyMode();
        if (_loading) return;
        _saveTimer ??= new Avalonia.Threading.DispatcherTimer(TimeSpan.FromSeconds(1.5), Avalonia.Threading.DispatcherPriority.Normal, (_, _) =>
        {
            _saveTimer!.Stop();
            Save();
        });
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void NotifyMode()
    {
        OnPropertyChanged(nameof(ShowAmount));
        OnPropertyChanged(nameof(AmountLabel));
        OnPropertyChanged(nameof(ModeSummary));
    }

    private void Save()
    {
        NotifyMode();
        if (_loading) return;
        _saveTimer?.Stop(); // this save includes any pending amount / unit change
        var mode = ModeInstant ? TrashMode.Instant : ModeOlderThan ? TrashMode.OlderThan : ModeInterval ? TrashMode.Interval : TrashMode.Off;
        _services.Store.Update(s =>
        {
            s.SetTrashMode(mode, DateTime.UtcNow);
            s.TrashAmount = (int)Math.Clamp(Amount, 1, 10_000);
            s.TrashUnit = (TimeUnitKind)Math.Clamp(UnitIndex, 0, 2);
            if (TrashMethod is not null) s.TrashMethodId = TrashMethod.Id;
        });
        _services.Autopilot.Reconfigure();
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        IReadOnlyList<TrashItem> items;
        try { items = await Task.Run(() => _services.Bin.GetItems()); }
        catch (Exception ex)
        {
            // RefreshCommand rethrows on the UI thread, so a read error must not escape.
            BinHasItems = false;
            BinSummary = "Unavailable";
            BinDetail = ex.Message;
            return;
        }
        long bytes = items.Sum(i => Math.Max(0, i.Size));
        BinHasItems = items.Count > 0;
        BinSummary = items.Count == 0 ? "Empty" : Format.Count(items.Count, "item");
        BinDetail = items.Count == 0 ? $"Nothing in the {BinName} right now." : $"{Format.Bytes(bytes)} waiting in the {BinName}";
    }

    [RelayCommand]
    private async Task ShredNowAsync()
    {
        if (IsBusy) return;
        IReadOnlyList<TrashItem> items;
        try { items = await Task.Run(() => _services.Bin.GetItems()); }
        catch (Exception ex) { Status = ex.Message; return; }
        if (items.Count == 0) { await RefreshAsync(); return; }
        if (ConfirmAsync is not null && !await ConfirmAsync(
                $"Shred the {BinName}?",
                $"{Format.Count(items.Count, "item")} ({Format.Bytes(items.Sum(i => Math.Max(0, i.Size)))}) will be overwritten and deleted. They can't be restored afterwards."))
            return;

        IsBusy = true;
        Progress = 0;
        Status = "Shredding…";
        _cts = new CancellationTokenSource();
        _services.BeginOperation();
        try
        {
            var progress = new Progress<ShredProgress>(p =>
            {
                Progress = p.Fraction * 100;
                Status = $"Shredding · {p.Fraction:P0}" + (p.BytesPerSecond > 0 ? $" · {Format.Rate(p.BytesPerSecond)}" : "");
            });
            var options = _services.Store.Settings.ToTrashOptions();
            var report = await _services.Bin.ShredAsync(items, options, progress, _cts.Token);
            _services.Store.Record(new ActivityEntry
            {
                WhenUtc = DateTime.UtcNow, Source = BinName, Method = options.Method.Name,
                Files = report.FilesShredded + report.FilesDeletedOnly, Bytes = report.BytesShredded,
                Errors = report.ErrorCount, Seconds = report.Elapsed.TotalSeconds,
            });
            Status = report.Cancelled ? "Stopped."
                : report.ErrorCount == 0 ? $"Done — {Format.Bytes(report.BytesShredded)} shredded in {Format.Duration(report.Elapsed)}."
                : $"Done, but {Format.Count(report.ErrorCount, "item")} could not be shredded (in use or access denied).";
        }
        catch (Exception ex) { Status = ex.Message; }
        finally
        {
            _services.EndOperation();
            IsBusy = false;
            await RefreshAsync();
        }
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();
}
