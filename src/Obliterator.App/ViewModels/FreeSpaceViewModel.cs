using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Obliterator.App.Services;
using Obliterator.Core;
using Obliterator.Core.Settings;

namespace Obliterator.App.ViewModels;

public sealed partial class DriveOption : ObservableObject
{
    public required string Root { get; init; }
    public required string Label { get; init; }
    public required string Format { get; init; }
    public long Free { get; init; }
    public long Total { get; init; }
    public double UsedPercent => Total <= 0 ? 0 : 100.0 * (Total - Free) / Total;
    public string Detail => $"{Core.Format.Bytes(Free)} free of {Core.Format.Bytes(Total)} · {Format}";
    public StorageMedia Media { get; init; }
    public string MediaLabel => Media switch { StorageMedia.SolidState => "SSD", StorageMedia.Rotational => "HDD", _ => "" };
    public bool HasMedia => Media != StorageMedia.Unknown;
    [ObservableProperty] private bool _isSelected;

    internal static DriveOption From(DriveSnapshot d) => new()
    {
        Root = d.Root, Label = d.Label, Format = d.Format, Free = d.Free, Total = d.Total, Media = d.Media,
    };
}

public sealed partial class FreeSpaceViewModel : ObservableObject
{
    private readonly AppServices _services;
    private CancellationTokenSource? _cts;

    public Func<string, string, Task<bool>>? ConfirmAsync { get; set; }
    public ObservableCollection<DriveOption> Drives { get; } = new();

    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _phase = "";
    [ObservableProperty] private string _detail = "";
    [ObservableProperty] private string _result = "";

    internal FreeSpaceViewModel(AppServices services)
    {
        _services = services;
        // Use the start-up scan when there is one; the page rescans whenever it's opened. Keeping the
        // scan in AppServices also lets the start-up clean-up look for leftovers on every drive.
        Fill(services.Drives ??= DriveScanner.Scan());
    }

    [RelayCommand]
    public void RefreshDrives()
    {
        var drives = DriveScanner.Scan();
        _services.Drives = drives;
        Fill(drives);
    }

    private void Fill(IEnumerable<DriveSnapshot> drives)
    {
        string? selected = Drives.FirstOrDefault(d => d.IsSelected)?.Root;
        Drives.Clear();
        foreach (var d in drives) Drives.Add(DriveOption.From(d));
        var pick = Drives.FirstOrDefault(d => d.Root == selected) ?? Drives.FirstOrDefault();
        if (pick is not null) pick.IsSelected = true;
    }

    /// <summary>A writable folder on the chosen volume for the temporary fill files.</summary>
    private static string WorkFolderFor(string root)
    {
        if (!OperatingSystem.IsWindows())
        {
            // Prefer the user's home or tmp when they live on that mount (the mount root itself is
            // usually not writable); otherwise the mount root. DriveInfo on Linux doesn't resolve the
            // mount of an arbitrary path, so pick the longest mount point that contains the candidate.
            string[] mounts;
            try { mounts = DriveInfo.GetDrives().Select(d => d.RootDirectory.FullName).ToArray(); }
            catch { return root; }
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            foreach (var candidate in new[] { home, "/var/tmp", "/tmp" })
            {
                if (string.IsNullOrEmpty(candidate) || !Directory.Exists(candidate)) continue;
                string? mount = mounts
                    .Where(m => candidate == m || candidate.StartsWith(m.TrimEnd('/') + "/", StringComparison.Ordinal))
                    .MaxBy(m => m.Length);
                if (mount == root) return candidate;
            }
            return root;
        }
        // On the system drive the root needs admin rights; use the temp folder there instead.
        string temp = Path.GetTempPath();
        if (string.Equals(Path.GetPathRoot(temp), root, StringComparison.OrdinalIgnoreCase)) return temp;
        return root;
    }

    [RelayCommand]
    private async Task StartAsync()
    {
        var drive = Drives.FirstOrDefault(d => d.IsSelected);
        if (drive is null || IsRunning) return;
        if (ConfirmAsync is not null && !await ConfirmAsync(
                $"Wipe free space on {drive.Label}?",
                $"Obliterator will fill the {Format.Bytes(drive.Free)} of free space with random data, then release it. " +
                "Your files are not touched, but the drive will be completely full for a while — save your work in other apps first."))
            return;

        IsRunning = true;
        Result = "";
        Progress = 0;
        Phase = "Starting…";
        Detail = "";
        _cts = new CancellationTokenSource();
        _services.BeginOperation();
        try
        {
            var progress = new Progress<FreeSpaceProgress>(p =>
            {
                Progress = p.Fraction * 100;
                Phase = $"{p.Phase} · {p.Fraction:P0}";
                Detail = $"{Format.Bytes(p.BytesDone)} of {Format.Bytes(p.BytesTotal)}" + (p.BytesPerSecond > 0 ? $" · {Format.Rate(p.BytesPerSecond)}" : "");
            });
            var (written, elapsed, cancelled) = await FreeSpaceWiper.WipeAsync(WorkFolderFor(drive.Root), progress, _cts.Token);
            _services.Store.Record(new ActivityEntry
            {
                WhenUtc = DateTime.UtcNow, Source = "Free space", Method = "Random fill", Files = 0, Bytes = 0, Seconds = elapsed.TotalSeconds,
            });
            Result = cancelled
                ? "Stopped. Temporary files were removed; free space was partially overwritten."
                : $"Done. Overwrote {Format.Bytes(written)} of free space in {Format.Duration(elapsed)}.";
        }
        catch (Exception ex) { Result = "Could not finish: " + ex.Message; }
        finally
        {
            _services.EndOperation();
            IsRunning = false;
            RefreshDrives();
        }
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();
}
