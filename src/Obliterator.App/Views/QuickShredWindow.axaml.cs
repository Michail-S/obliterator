using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Obliterator.App.Services;
using Obliterator.App.ViewModels;
using Obliterator.Core;
using Obliterator.Core.Settings;

namespace Obliterator.App.Views;

/// <summary>
/// The compact confirm → progress → result window used by the right-click "Shred permanently" verb.
/// One window collects the whole Explorer selection (see App.QueueQuickShred).
/// </summary>
public partial class QuickShredWindow : Window
{
    private readonly AppServices _services = null!;
    private readonly List<string> _paths = new();
    private readonly ObservableCollection<string> _display = new();
    private CancellationTokenSource? _cts;
    private bool _started;
    private DispatcherTimer? _autoClose;
    private int _measureVersion;

    public QuickShredWindow() => InitializeComponent(); // designer

    internal QuickShredWindow(AppServices services, IEnumerable<string> paths)
    {
        _services = services;
        InitializeComponent();
        ItemsList.ItemsSource = _display;

        var methods = MethodOption.CreateAll(services.Store.Settings.MethodId);
        MethodBox.ItemsSource = methods;
        MethodBox.SelectedItem = methods.First(m => m.IsSelected);

        WarningText.Text = "Overwritten, verified and deleted. This can't be undone — not even from the "
                           + (OperatingSystem.IsWindows() ? "Recycle Bin." : "Trash.");
        TryAddPaths(paths); // may replace the warning with a protected-path message

        CancelButton.Click += (_, _) => Close();
        ShredButton.Click += async (_, _) => await RunAsync();
        StopButton.Click += (_, _) => _cts?.Cancel();
        CloseButton.Click += (_, _) => Close();
        PointerPressed += (_, e) => { if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e); };
        KeyDown += (_, e) => { if (e.Key == Key.Escape && !_started) Close(); };
        Closing += (_, e) =>
        {
            if (_started && _cts is { IsCancellationRequested: false } && ProgressPanel.IsVisible)
            {
                e.Cancel = true; // don't vanish mid-shred; Stop first
            }
        };
    }

    /// <summary>Adds more selected items while the user hasn't confirmed yet.</summary>
    public bool TryAddPaths(IEnumerable<string> paths)
    {
        if (_started) return false;
        var cmp = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        foreach (var p in paths)
        {
            string full;
            try { full = PathGuard.Normalize(p); } catch { continue; }
            if (_paths.Contains(full, cmp)) continue;
            if (!File.Exists(full) && !Directory.Exists(full)) continue;
            _paths.Add(full);
            _display.Add(full);
        }
        UpdateHeader();
        return true;
    }

    private async void UpdateHeader()
    {
        TitleText.Text = _paths.Count == 1
            ? $"Shred “{Path.GetFileName(_paths[0])}”?"
            : $"Shred {Format.Count(_paths.Count, "item")}?";
        ShredButton.IsEnabled = _paths.Count > 0;

        var blocked = _paths.Select(PathGuard.GetProtectionReason).FirstOrDefault(r => r is not null);
        if (blocked is not null)
        {
            WarningText.Text = blocked;
            ShredButton.IsEnabled = false;
        }

        // Adding up a large folder takes a while; measure off the UI thread so the window opens at once.
        int version = ++_measureVersion;
        var paths = _paths.ToList();
        SubtitleText.Text = "Measuring…";
        try
        {
            var (bytes, files) = await Task.Run(() => Shredder.Measure(paths));
            if (version == _measureVersion && !_started)
                SubtitleText.Text = $"{Format.Count(files, "file")} · {Format.Bytes(bytes)}";
        }
        catch (Exception)
        {
            if (version == _measureVersion && !_started) SubtitleText.Text = "";
        }
    }

    private async Task RunAsync()
    {
        if (_started || _paths.Count == 0) return;
        _started = true;
        var method = (MethodBox.SelectedItem as MethodOption)?.Method ?? _services.Store.Settings.Method;
        ConfirmPanel.IsVisible = false;
        ProgressPanel.IsVisible = true;
        TitleText.Text = "Shredding…";
        _cts = new CancellationTokenSource();
        _services.BeginOperation();
        ShredReport? report = null;
        try
        {
            var progress = new Progress<ShredProgress>(p =>
            {
                Bar.Value = p.Fraction * 100;
                ProgressText.Text = $"{p.Fraction:P0} · {p.ItemsDone} of {p.ItemsTotal} items" + (p.BytesPerSecond > 0 ? $" · {Format.Rate(p.BytesPerSecond)}" : "");
            });
            var options = _services.Store.Settings.ToShredOptions() with { Method = method };
            report = await new Shredder().ShredAsync(_paths, options, progress, _cts.Token);
            _services.Store.Record(new ActivityEntry
            {
                WhenUtc = DateTime.UtcNow, Source = "Right-click", Method = method.Name,
                Files = report.FilesShredded + report.FilesDeletedOnly, Bytes = report.BytesShredded,
                Errors = report.ErrorCount, Seconds = report.Elapsed.TotalSeconds,
            });
        }
        catch (Exception ex)
        {
            TitleText.Text = "Something went wrong";
            SubtitleText.Text = ex.Message;
        }
        finally
        {
            _services.EndOperation();
        }

        ProgressPanel.IsVisible = false;
        ItemsBox.IsVisible = false;
        ResultPanel.IsVisible = true;
        _cts = null;
        if (report is null) return;

        IssuesList.ItemsSource = report.Issues.Take(100)
            .Select(i => new IssueRow { Name = i.Path, Message = i.Message, IsError = i.Kind == IssueKind.Error }).ToList();
        IssuesScroll.IsVisible = report.Issues.Count > 0;

        TitleText.Text = report.Cancelled ? "Stopped" : report.ErrorCount == 0 ? "Gone for good." : "Finished with problems";
        SubtitleText.Text = $"{Format.Count(report.FilesShredded, "file")} shredded · {Format.Bytes(report.BytesShredded)} · {Format.Duration(report.Elapsed)}";

        if (report.Success && report.Issues.Count == 0)
        {
            // Clean success: close by itself after a moment.
            _autoClose = new DispatcherTimer(TimeSpan.FromSeconds(1.6), DispatcherPriority.Normal, (_, _) => { _autoClose?.Stop(); Close(); });
            _autoClose.Start();
        }
    }
}
