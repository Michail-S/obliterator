using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Obliterator.App.Services;
using Obliterator.Core;
using Obliterator.Core.Integration;
using Obliterator.Core.Settings;
using Obliterator.Core.Trash;

namespace Obliterator.App.ViewModels;

/// <summary>Words that differ between Windows and Linux, so the setup speaks the user's platform.</summary>
internal static class OsTerms
{
    public static readonly bool IsWindows = OperatingSystem.IsWindows();
    public static string Bin => IsWindows ? "Recycle Bin" : "Trash";
    public static string OsName => IsWindows ? "Windows" : "Linux";
    public static string Computer => IsWindows ? "PC" : "computer";
    public static string FileManager => IsWindows ? "File Explorer" : "your file manager";
    public static string DiskEncryption => IsWindows ? "BitLocker" : "LUKS";
    public static string Launcher => IsWindows ? "Start menu" : "app launcher";

    /// <summary>"A", "A and B", "A, B and C".</summary>
    public static string JoinAnd(IReadOnlyList<string> items) => items.Count switch
    {
        0 => "",
        1 => items[0],
        _ => string.Join(", ", items.Take(items.Count - 1)) + " and " + items[^1],
    };
}

/// <summary>One screen of the first-run setup.</summary>
public abstract class OnboardingStep : ObservableObject
{
    /// <summary>Name in the progress bar, or null for the welcome and summary screens, which sit outside it.</summary>
    public virtual string? ProgressLabel => null;

    public virtual string ContinueText => "Continue";

    /// <summary>Called every time the step comes into view.</summary>
    public virtual void OnShown() { }
}

/// <summary>
/// Comes before everything else when Obliterator runs from somewhere other than its install location, which
/// usually means straight from the download. Installing copies it to a per-user folder, registers it like any
/// other app and restarts from there; the user can also keep running this copy as it is.
/// </summary>
public sealed partial class InstallStep : OnboardingStep
{
    private readonly AppServices _services;
    /// <summary>The hand-over failed, so the setup carries on in this process instead.</summary>
    private bool _carryOnHere;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ContinueText))] private bool _isBusy;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasError))] private string? _error;

    internal InstallStep(AppServices services, InstallOffer offer)
    {
        _services = services;
        Offer = offer;
        string self = SystemIntegration.CurrentExecutable;
        string installPath = services.Integration.InstallPath;
        InstallFolder = Path.GetDirectoryName(installPath) ?? installPath;
        FileName = Path.GetFileName(self);
        // Version first: the folder is often long enough to be trimmed.
        FromDetail = $"Version {offer.RunningVersion} · {Path.GetDirectoryName(self)}";
        ToTitle = IsOpenInstalled && offer.InstalledVersion is { } installed ? $"Obliterator {installed}" : $"Obliterator {offer.RunningVersion}";
        Registrations = OsTerms.IsWindows ? ["Start menu", "Settings › Apps", "Win+R: obliterator"] : ["App launcher", "~/.local/bin"];
    }

    public InstallOffer Offer { get; }
    public bool IsOpenInstalled => Offer.Kind == InstallOfferKind.OpenInstalled;
    public bool HasError => Error is not null;

    public override string ContinueText => (IsBusy, _carryOnHere, Offer.Kind) switch
    {
        (true, _, InstallOfferKind.OpenInstalled) => "Opening…",
        (true, _, InstallOfferKind.Update) => "Updating…",
        (true, _, _) => "Installing…",
        (_, true, _) => "Continue",
        (_, _, InstallOfferKind.Update) => $"Update to {Offer.RunningVersion}",
        (_, _, InstallOfferKind.OpenInstalled) => "Open installed copy",
        _ => "Install",
    };

    public string DeclineText => IsOpenInstalled ? "Use this copy" : "Run without installing";

    public string Eyebrow => Offer.Kind switch
    {
        InstallOfferKind.Update => "UPDATE",
        InstallOfferKind.OpenInstalled => "ALREADY INSTALLED",
        _ => "BEFORE YOU START",
    };

    public string Headline => Offer.Kind switch
    {
        InstallOfferKind.Update => "Update Obliterator?",
        InstallOfferKind.OpenInstalled => "Obliterator is already installed.",
        _ => "Install Obliterator?",
    };

    public string Lead => Offer.Kind switch
    {
        InstallOfferKind.Update =>
            (Offer.InstalledVersion is { } v ? $"Version {v} is installed on this {OsTerms.Computer}." : $"An older copy is installed on this {OsTerms.Computer}.") +
            $" Updating replaces it with this download ({Offer.RunningVersion}). Your settings and history stay as they are.",
        InstallOfferKind.OpenInstalled => Offer.InstalledIsNewer
            ? $"This {OsTerms.Computer} already has version {Offer.InstalledVersion}, which is newer than this download ({Offer.RunningVersion}). " +
              "Open the installed copy instead, so there's only one Obliterator to keep track of."
            : $"This download is the version that's already installed ({Offer.RunningVersion}). " +
              "Open the installed copy instead, so there's only one Obliterator to keep track of.",
        _ => $"You're running Obliterator straight from the file you downloaded. Installing takes a moment and makes it a regular app on this {OsTerms.Computer}.",
    };

    public string LauncherTitle => OsTerms.IsWindows ? "In the Start menu and Settings › Apps" : "In your app launcher";
    public string LauncherText => OsTerms.IsWindows
        ? "Open it like any other app, and uninstall it from Settings › Apps whenever you like."
        : "Open it like any other app. To remove it later, run obliterator --uninstall.";
    public string ShortcutsText =>
        $"The right-click menu and starting with your {OsTerms.Computer} use the installed copy, so you can delete the download.";
    public string FolderText => $"Installed in {InstallFolder}.";
    public string FootNote => Offer.Kind switch
    {
        InstallOfferKind.OpenInstalled => "This copy closes and the installed one opens in its place.",
        InstallOfferKind.Update => "Obliterator closes, in the tray too, and restarts with the new version. You can delete the downloaded file afterwards.",
        _ => "Obliterator restarts from its new location. You can delete the downloaded file afterwards.",
    };

    // The picture on the right: this file, an arrow, and the app where it ends up.
    public string FileName { get; }
    public string FromDetail { get; }
    public string ToTitle { get; }
    public string InstallFolder { get; }
    public IReadOnlyList<string> Registrations { get; }

    /// <summary>
    /// Installs (unless the installed copy is to be opened as it is) and hands over to the installed copy, which
    /// closes this process. Returns true only when the setup should carry on here instead: after a failed
    /// hand-over the user gets a "Continue" button rather than a retry loop.
    /// </summary>
    internal async Task<bool> RunAsync()
    {
        if (_carryOnHere) return true;
        Error = null;
        var integration = _services.Integration;
        string target = integration.InstallPath;
        IsBusy = true;

        if (Offer.Kind != InstallOfferKind.OpenInstalled)
        {
            try
            {
                if (_services.ActiveOperations > 0) throw new InvalidOperationException("Wait for the running shred to finish first.");
                byte[]? icon = App.LoadIconPng();
                await Task.Run(() =>
                {
                    integration.Install(icon, Brand.Version);
                    // Shortcuts that are already on follow the app to its new home.
                    if (SetupStep.SafeGet(integration.IsContextMenuEnabled)) integration.SetContextMenu(true, target);
                    if (SetupStep.SafeGet(integration.IsStartAtLoginEnabled)) integration.SetStartAtLogin(true, target);
                });
            }
            catch (Exception ex)
            {
                IsBusy = false;
                Error = $"Couldn't install: {ex.Message.TrimEnd('.')}. You can keep using this copy and install it later from Integrations.";
                return false;
            }
        }

        try
        {
            App.Current!.HandOverTo(target);
            return false; // this process is on its way out
        }
        catch (Exception ex)
        {
            _carryOnHere = true;
            IsBusy = false; // also refreshes ContinueText, now "Continue"
            Error = IsOpenInstalled
                ? $"Couldn't open the installed copy ({ex.Message.TrimEnd('.')}). Continue to use this one."
                : $"Installed, but the installed copy didn't start ({ex.Message.TrimEnd('.')}). Continue here for now and open Obliterator from the {OsTerms.Launcher} next time.";
            return false;
        }
    }

    /// <summary>Keeps running this copy and stops asking for it. A newly downloaded copy (another path) asks again.</summary>
    internal void Decline() => _services.Store.Update(s => s.InstallDeclinedFor = SystemIntegration.CurrentExecutable);
}

public sealed class WelcomeStep : OnboardingStep
{
    public override string ContinueText => "Get started";

    public string PrivacyNote { get; } =
        $"No account, no telemetry, no network access. Everything stays on this {OsTerms.Computer}.";

    public string QuestionsNote { get; } = $"Security level, the {OsTerms.Bin} and shortcuts. About a minute in all.";
}

public sealed class WhyStep : OnboardingStep
{
    public override string? ProgressLabel => "Why";

    public string Lead { get; } =
        $"When you delete a file and empty the {OsTerms.Bin}, {OsTerms.OsName} only removes its name and marks " +
        "its space as free. The contents stay on the disk, byte for byte, until something else happens to be written there.";

    public string HandOver { get; } =
        $"Selling, donating or sending a {OsTerms.Computer} for repair hands those leftovers over too.";
}

public sealed class HowStep : OnboardingStep
{
    public override string? ProgressLabel => "How it works";

    public string OverwriteDetail { get; } =
        "The contents are replaced with random data or fixed patterns, as many passes as your security level asks for, " +
        "including the slack after the end of the file" + (OsTerms.IsWindows ? " and hidden NTFS streams." : ".");
}

/// <summary>What shredding can't reach, made concrete with this computer's drives and cloud-sync folders.</summary>
public sealed partial class LimitsStep : OnboardingStep
{
    private readonly AppServices _services;
    private bool _loadStarted;

    public override string? ProgressLabel => "Good to know";

    public string FlashText { get; } =
        "The drive may write each pass to fresh memory cells and keep the old ones until it tidies up internally. " +
        $"Shredding still defeats recovery apps; for full certainty, also turn on {OsTerms.DiskEncryption} disk encryption.";

    public string CloudGeneral { get; } =
        "Sync services keep their own copies in an online recycle bin and version history. Delete those on the service's website too.";

    public string BackupText { get; } = OsTerms.IsWindows
        ? "Backups, File History and System Restore points have copies of their own that shredding can't touch."
        : "Backups and file-system snapshots (Btrfs, ZFS, Timeshift) have copies of their own that shredding can't touch.";

    public ObservableCollection<DriveRow> Drives { get; } = new();

    [ObservableProperty] private bool _isLoading = true;
    [ObservableProperty] private bool _hasCloud;
    [ObservableProperty] private string _cloudText = "";
    [ObservableProperty] private string _advice = "";

    internal LimitsStep(AppServices services) => _services = services;

    public override void OnShown()
    {
        if (_loadStarted) return;
        _loadStarted = true;
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            // Normally ready from the start-up checks; only a launch without the splash screen can get here first.
            var drives = _services.Drives ?? await Task.Run(DriveScanner.Scan);
            var sync = _services.SyncFolders.Count > 0 ? _services.SyncFolders : await Task.Run(SyncFolders.Detect);

            foreach (var d in drives.Take(5)) Drives.Add(DriveRow.From(d));

            var flash = drives.Where(d => d.Media == StorageMedia.SolidState).Select(d => d.Root.TrimEnd('\\')).ToList();
            Advice = flash.Count > 0
                ? $"{OsTerms.JoinAnd(flash)} {(flash.Count == 1 ? "is" : "are")} flash storage. Shredding there defeats recovery " +
                  $"apps; for full certainty, turn on {OsTerms.DiskEncryption} as well."
                : drives.Any(d => d.Media == StorageMedia.Rotational)
                    ? "These are hard disks, where overwriting in place is reliable."
                    : $"The drive type couldn't be detected. If it's an SSD, turn on {OsTerms.DiskEncryption} as well for full certainty.";

            var providers = sync.Select(f => f.Provider).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            HasCloud = providers.Count > 0;
            CloudText = HasCloud
                ? $"{OsTerms.JoinAnd(providers)} {(providers.Count == 1 ? "syncs" : "sync")} folders on this {OsTerms.Computer}. " +
                  "Obliterator warns you before shredding inside them."
                : "No cloud-sync folders found. If you add one later, Obliterator warns you before shredding inside it.";
        }
        finally
        {
            IsLoading = false;
        }
    }
}

public sealed class DriveRow
{
    public required string Name { get; init; }
    public required string Detail { get; init; }
    public required string Media { get; init; }
    public required bool IsFlash { get; init; }
    public required bool IsRotational { get; init; }
    public required double UsedPercent { get; init; }

    internal static DriveRow From(DriveSnapshot d) => new()
    {
        Name = d.Label,
        Detail = $"{d.Format} · {Format.Bytes(d.Free)} free of {Format.Bytes(d.Total)}",
        Media = d.Media switch
        {
            StorageMedia.SolidState => d.Removable ? "USB flash" : "SSD",
            StorageMedia.Rotational => "Hard drive",
            _ => d.Removable ? "Removable" : "Unknown type",
        },
        IsFlash = d.Media == StorageMedia.SolidState,
        IsRotational = d.Media == StorageMedia.Rotational,
        UsedPercent = d.Total > 0 ? 100.0 * (d.Total - d.Free) / d.Total : 0,
    };
}

/// <summary>Question 1: the default security level, and whether to read the result back.</summary>
public sealed partial class LevelStep : OnboardingStep
{
    private readonly AppServices _services;

    public override string? ProgressLabel => "Security";

    /// <summary>The everyday levels. The 7- and 35-pass ones stay on the Home page, unless one is already the default.</summary>
    public IReadOnlyList<MethodOption> Options { get; }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Method))] private MethodOption _selected;
    [ObservableProperty] private bool _verify;
    [ObservableProperty] private string _estimate = "";

    public WipeMethod Method => Selected.Method;

    internal LevelStep(AppServices services)
    {
        _services = services;
        var current = services.Store.Settings.Method;
        Options = WipeMethods.All
            .Where(m => m.Level <= 4 || m == current)
            .Select(m => new MethodOption(m, m == current))
            .ToList();
        _selected = Options.First(o => o.IsSelected);
        _verify = services.Store.Settings.Verify;
        foreach (var option in Options)
            option.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(MethodOption.IsSelected) && option.IsSelected) Selected = option;
            };
    }

    public override void OnShown() => UpdateEstimates();

    partial void OnSelectedChanged(MethodOption value) => UpdateEstimates();

    partial void OnVerifyChanged(bool value) => UpdateEstimates();

    private void UpdateEstimates()
    {
        var bench = _services.Benchmark;
        bool zeroFinish = _services.Store.Settings.ZeroFinish;
        foreach (var option in Options) option.UpdateEstimate(0, zeroFinish, Verify, bench);

        if (bench is null || bench.DiskWriteBytesPerSecond <= 0)
        {
            Estimate = "Time estimates appear once the start-up speed test has run.";
            return;
        }
        var time = EngineDiagnostics.Estimate(1L << 30, Method, zeroFinish, Verify, bench);
        Estimate = $"On this {OsTerms.Computer}, shredding 1 GB at this level takes about {Format.Duration(time)}" +
                   (Verify ? ", read-back included." : ".");
    }
}

public sealed record GraceOption(int Amount, TimeUnitKind Unit)
{
    public string Label => Unit switch
    {
        TimeUnitKind.Minutes => Format.Count(Amount, "minute"),
        TimeUnitKind.Hours => Format.Count(Amount, "hour"),
        _ => Format.Count(Amount, "day"),
    };

    public TimeSpan Span => AppSettings.SpanOf(Amount, Unit);

    public override string ToString() => Label;
}

/// <summary>Question 2: what the trash autopilot does with the Recycle Bin / Trash.</summary>
public sealed partial class BinStep : OnboardingStep
{
    private readonly AppServices _services;
    private IReadOnlyList<TrashItem>? _items;
    private bool _itemsUnavailable, _loadStarted;

    public override string? ProgressLabel => OsTerms.Bin;
    public string BinName => OsTerms.Bin;

    public string Lead { get; } =
        $"Emptying the {OsTerms.Bin} doesn't overwrite anything. Trash autopilot can shred what lands there for you.";

    public string OffText { get; } =
        $"The {OsTerms.Bin} works as usual. Shred it by hand any time from the tray or the Trash autopilot page.";

    public string FootNote { get; }

    public IReadOnlyList<GraceOption> GraceOptions { get; }

    /// <summary>
    /// The setup doesn't offer to create a schedule (it's the least common mode and needs more explaining), but a
    /// user who already runs one, and replays the setup, can keep it.
    /// </summary>
    public bool HasSchedule { get; }
    public string ScheduleText { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ModeOff), nameof(ModeOlderThan), nameof(ModeInstant), nameof(ModeInterval), nameof(HoldText))]
    private TrashMode _mode;

    private GraceOption _grace;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasNotice))] private string _notice = "";
    [ObservableProperty] private bool _noticeIsWarning;

    public bool HasNotice => Notice.Length > 0;

    public GraceOption Grace
    {
        get => _grace;
        set
        {
            // The ComboBox can push null while the step's view is being torn down; a period is always selected.
            if (value is null || value == _grace) return;
            _grace = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HoldText));
            // Picking a period is a clear enough answer on its own.
            Mode = TrashMode.OlderThan;
            UpdateNotice();
        }
    }

    public bool ModeOff { get => Mode == TrashMode.Off; set { if (value) Mode = TrashMode.Off; } }
    public bool ModeOlderThan { get => Mode == TrashMode.OlderThan; set { if (value) Mode = TrashMode.OlderThan; } }
    public bool ModeInstant { get => Mode == TrashMode.Instant; set { if (value) Mode = TrashMode.Instant; } }
    public bool ModeInterval { get => Mode == TrashMode.Interval; set { if (value) Mode = TrashMode.Interval; } }

    /// <summary>How long a deleted file stays in the bin under the chosen mode (second line under the bin).</summary>
    public string HoldText => Mode switch
    {
        TrashMode.Instant => "For about 2 seconds",
        TrashMode.OlderThan => $"Restorable for {Grace.Label}",
        TrashMode.Interval => "Until the next run",
        _ => "Until you empty it",
    };

    internal BinStep(AppServices services)
    {
        _services = services;
        var s = services.Store.Settings;
        var stored = new GraceOption(Math.Max(1, s.TrashAmount), s.TrashUnit);
        GraceOptions = new[] { 1, 3, 7, 14, 30 }
            .Select(days => new GraceOption(days, TimeUnitKind.Days))
            .Append(stored)
            .DistinctBy(o => o.Span)
            .OrderBy(o => o.Span)
            .ToList();
        _grace = GraceOptions.First(o => o.Span == stored.Span);
        _mode = s.TrashMode;
        HasSchedule = s.TrashMode == TrashMode.Interval;
        ScheduleText = $"Everything in the {OsTerms.Bin} is shredded every {stored.Label}, as set on the Trash autopilot page.";
        var method = s.TrashMethod;
        FootNote = $"Autopilot works while Obliterator is open or in the tray, and uses {method.LevelName} ({method.Name}, " +
                   $"{method.ShortName}). You can change either on the Trash autopilot page.";
    }

    public override void OnShown()
    {
        UpdateNotice();
        if (_loadStarted) return;
        _loadStarted = true;
        _ = LoadItemsAsync();
    }

    private async Task LoadItemsAsync()
    {
        try { _items = await Task.Run(() => _services.Bin.GetItems()); }
        catch (Exception) { _itemsUnavailable = true; } // the notice falls back to a general wording
        UpdateNotice();
    }

    partial void OnModeChanged(TrashMode value) => UpdateNotice();

    /// <summary>
    /// Says up front what finishing the setup will do to what is already in the bin; the grace-period mode
    /// shreds old items straight away, which must never come as a surprise.
    /// </summary>
    private void UpdateNotice()
    {
        NoticeIsWarning = false;
        switch (Mode)
        {
            case TrashMode.OlderThan when _items is not null:
                var due = TrashAutopilot.OlderThan(_items, Grace.Span, DateTime.UtcNow).ToList();
                NoticeIsWarning = due.Count > 0;
                Notice = due.Count == 0
                    ? $"Nothing in your {BinName} is older than {Grace.Label} yet, so nothing is shredded right away."
                    : $"{Format.Count(due.Count, "item")} ({Format.Bytes(due.Sum(i => Math.Max(0, i.Size)))}) in your {BinName} " +
                      $"{(due.Count == 1 ? "is" : "are")} already older than {Grace.Label} and will be shredded as soon as you finish.";
                break;
            case TrashMode.OlderThan:
                NoticeIsWarning = _itemsUnavailable;
                Notice = _itemsUnavailable
                    ? $"Anything in your {BinName} older than {Grace.Label} will be shredded as soon as you finish."
                    : "";
                break;
            case TrashMode.Instant:
                Notice = $"Items already in your {BinName} are left alone. Only what you delete from now on is shredded.";
                break;
            default:
                Notice = "";
                break;
        }
    }
}

/// <summary>Question 3: system shortcuts, and the theme (which previews live).</summary>
public sealed partial class SetupStep : OnboardingStep
{
    private readonly AppServices _services;
    private readonly bool _startsAtLoginNow;
    private bool _startTouched, _suggesting;
    private string _theme;

    public override string? ProgressLabel => "Shortcuts";
    public override string ContinueText => "Finish setup";

    public string ContextMenuHint { get; }
    public string LoginHint { get; } = "Starts quietly in the tray, so Trash autopilot keeps working.";
    public string AutopilotHint { get; } =
        "Trash autopilot only runs while Obliterator is open or in the tray. Turn this on to keep it working after a restart.";
    public string FileManager => OsTerms.FileManager;

    [ObservableProperty] private bool _contextMenu;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowAutopilotHint))] private bool _startAtLogin;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowAutopilotHint))] private bool _autopilotOn;

    public bool ShowAutopilotHint => AutopilotOn && !StartAtLogin;

    public bool ThemeSystem { get => _theme == "system"; set { if (value) SetTheme("system"); } }
    public bool ThemeLight { get => _theme == "light"; set { if (value) SetTheme("light"); } }
    public bool ThemeDark { get => _theme == "dark"; set { if (value) SetTheme("dark"); } }

    internal SetupStep(AppServices services, bool firstRun)
    {
        _services = services;
        var integration = services.Integration;
        ContextMenuHint = OsTerms.IsWindows
            ? "Adds “Shred permanently” when you right-click files and folders. On Windows 11 it's under “Show more options”."
            : $"Adds “Shred permanently” to the right-click menu of {integration.ContextMenuTargets}.";
        // Recommended on a first run; when replayed, the switches show what is actually installed.
        _contextMenu = firstRun || SafeGet(integration.IsContextMenuEnabled);
        _startAtLogin = _startsAtLoginNow = SafeGet(integration.IsStartAtLoginEnabled);
        _theme = services.Store.Settings.Theme is "light" or "dark" ? services.Store.Settings.Theme : "system";
    }

    /// <summary>
    /// Pre-sets "Start with my computer" to suit the autopilot answer, since autopilot needs the app running,
    /// until the user flips the switch themselves.
    /// </summary>
    internal void SuggestStartAtLogin(bool autopilotOn)
    {
        AutopilotOn = autopilotOn;
        if (_startTouched) return;
        _suggesting = true;
        StartAtLogin = autopilotOn || _startsAtLoginNow;
        _suggesting = false;
    }

    partial void OnStartAtLoginChanged(bool value)
    {
        if (!_suggesting) _startTouched = true;
    }

    private void SetTheme(string theme)
    {
        if (_theme == theme) return;
        _theme = theme;
        // Saved and applied straight away: the setup itself is the preview.
        _services.Store.Update(s => s.Theme = theme);
        App.Current?.ApplyTheme(theme);
        OnPropertyChanged(nameof(ThemeSystem));
        OnPropertyChanged(nameof(ThemeLight));
        OnPropertyChanged(nameof(ThemeDark));
    }

    internal string ThemeName => _theme switch { "light" => "Light", "dark" => "Dark", _ => "Matches the system" };

    internal static bool SafeGet(Func<bool> query)
    {
        try { return query(); }
        catch { return false; }
    }
}

public sealed partial class DoneStep : OnboardingStep
{
    public override string ContinueText => "Start shredding";

    public ObservableCollection<SummaryRow> Summary { get; } = new();
    public ObservableCollection<string> Problems { get; } = new();

    [ObservableProperty] private bool _hasProblems;
    [ObservableProperty] private string _tip = "";

    internal void Show(IEnumerable<SummaryRow> summary, IEnumerable<string> problems, bool contextMenu)
    {
        Summary.Clear();
        foreach (var row in summary) Summary.Add(row);
        Problems.Clear();
        foreach (var problem in problems) Problems.Add(problem);
        HasProblems = Problems.Count > 0;
        Tip = contextMenu
            ? $"To shred something, drop it onto the Home page, or right-click it in {OsTerms.FileManager} and choose “Shred permanently”."
            : "To shred something, drop it onto the Home page, or pick it with “Add files”.";
    }
}

public sealed record SummaryRow(string Label, string Value);

/// <summary>One segment of the progress bar in the setup's footer.</summary>
public sealed partial class ProgressSegment(string label) : ObservableObject
{
    public string Label { get; } = label;

    [ObservableProperty] private bool _isDone;
    [ObservableProperty] private bool _isCurrent;
}
