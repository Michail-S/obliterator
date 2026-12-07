using CommunityToolkit.Mvvm.ComponentModel;
using Obliterator.App.Services;
using Obliterator.Core.Integration;
using Obliterator.Core.Settings;

namespace Obliterator.App.ViewModels;

public enum Page { Shred, Autopilot, FreeSpace, Integrations, Settings }

public sealed partial class MainViewModel : ObservableObject
{
    private readonly AppServices _services;

    public ShredViewModel Shred { get; }
    public AutopilotViewModel Autopilot { get; }
    public FreeSpaceViewModel FreeSpace { get; }
    public IntegrationsViewModel Integrations { get; }
    public SettingsViewModel Settings { get; }

    [ObservableProperty] private Page _page = Page.Shred;
    [ObservableProperty] private object? _currentPage;
    [ObservableProperty] private string _autopilotBadge = "";
    [ObservableProperty] private string _engineStatus = "";
    [ObservableProperty] private bool _engineOk;
    [ObservableProperty] private bool _engineFailed;

    /// <summary>The install offer and/or first-run setup while showing. It covers the whole window below the app bar.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsOnboarding))] private OnboardingViewModel? _onboarding;

    public bool IsOnboarding => Onboarding is not null;

    public bool IsShred { get => Page == Page.Shred; set { if (value) Page = Page.Shred; } }
    public bool IsAutopilot { get => Page == Page.Autopilot; set { if (value) Page = Page.Autopilot; } }
    public bool IsFreeSpace { get => Page == Page.FreeSpace; set { if (value) Page = Page.FreeSpace; } }
    public bool IsIntegrations { get => Page == Page.Integrations; set { if (value) Page = Page.Integrations; } }
    public bool IsSettings { get => Page == Page.Settings; set { if (value) Page = Page.Settings; } }

    internal MainViewModel(AppServices services)
    {
        _services = services;
        Shred = new ShredViewModel(services);
        Autopilot = new AutopilotViewModel(services);
        FreeSpace = new FreeSpaceViewModel(services);
        Integrations = new IntegrationsViewModel(services);
        Settings = new SettingsViewModel(services);
        Settings.MethodChanged += Shred.SyncMethodFromSettings;
        Settings.IntroductionRequested += StartOnboarding;
        Integrations.InstallRequested += StartInstall;
        services.Store.Changed += () => Avalonia.Threading.Dispatcher.UIThread.Post(UpdateBadge);
        services.HealthChanged += () => Avalonia.Threading.Dispatcher.UIThread.Post(UpdateEngineStatus);
        UpdateBadge();
        UpdateEngineStatus();
        CurrentPage = Shred;
    }

    /// <summary>
    /// Shows what hasn't been dealt with yet: the offer to install, when running from a download the user hasn't
    /// said no to, and the setup until it has been finished or skipped once.
    /// </summary>
    public void StartFirstRun()
    {
        if (Onboarding is not null) return;
        var offer = _services.GetInstallOffer();
        bool setupDone = _services.Store.Settings.OnboardingDone;
        if (offer.Kind == InstallOfferKind.None && setupDone) return;
        Show(new OnboardingViewModel(_services, offer, includeSetup: !setupDone));
    }

    /// <summary>The install offer on its own, asked for from Integrations; shown even if it was declined before.</summary>
    public void StartInstall()
    {
        if (Onboarding is not null) return;
        var offer = _services.GetInstallOffer(askAgain: true);
        if (offer.Kind == InstallOfferKind.None) return;
        Show(new OnboardingViewModel(_services, offer, includeSetup: false));
    }

    /// <summary>Replays the setup (Preferences); does nothing if something is already showing.</summary>
    public void StartOnboarding()
    {
        if (Onboarding is not null) return;
        Show(new OnboardingViewModel(_services));
    }

    private void Show(OnboardingViewModel setup)
    {
        setup.Closed += () =>
        {
            Onboarding = null;
            // The setup writes the same settings these pages edit; show them as they are now.
            Settings.Load();
            Autopilot.LoadFromSettings();
            Integrations.Load();
            Shred.SyncMethodFromSettings();
            // After the setup start on Home; a declined install offer goes back to wherever the user was.
            if (setup.IncludesSetup) Page = Page.Shred;
        };
        Onboarding = setup;
    }

    private void UpdateEngineStatus()
    {
        var test = _services.SelfTest;
        var bench = _services.Benchmark;
        EngineOk = test?.Passed == true;
        EngineFailed = test is { Passed: false };
        EngineStatus = test switch
        {
            null => "Engine not tested yet",
            { Passed: false } => "Engine self-test failed",
            _ => "Engine verified" + (bench is null ? "" : $" · {Core.Format.Rate(bench.DiskWriteBytesPerSecond)}"),
        };
    }

    private void UpdateBadge()
    {
        var s = _services.Store.Settings;
        AutopilotBadge = s.TrashMode switch
        {
            TrashMode.Instant => "Instant",
            TrashMode.OlderThan => $"After {s.TrashAmount}{UnitShort(s.TrashUnit)}",
            TrashMode.Interval => $"Every {s.TrashAmount}{UnitShort(s.TrashUnit)}",
            _ => "Off",
        };
    }

    private static string UnitShort(TimeUnitKind u) => u switch { TimeUnitKind.Minutes => "m", TimeUnitKind.Hours => "h", _ => "d" };

    partial void OnPageChanged(Page value)
    {
        OnPropertyChanged(nameof(IsShred));
        OnPropertyChanged(nameof(IsAutopilot));
        OnPropertyChanged(nameof(IsFreeSpace));
        OnPropertyChanged(nameof(IsIntegrations));
        OnPropertyChanged(nameof(IsSettings));
        CurrentPage = value switch
        {
            Page.Autopilot => Autopilot,
            Page.FreeSpace => FreeSpace,
            Page.Integrations => Integrations,
            Page.Settings => Settings,
            _ => Shred,
        };
        if (value == Page.Autopilot) _ = Autopilot.RefreshAsync();
        if (value == Page.FreeSpace) FreeSpace.RefreshDrives();
        if (value == Page.Integrations) Integrations.Load();
        if (value == Page.Settings) Settings.Load(); // the Home page edits the same method / verify settings
        if (value == Page.Shred) Shred.RefreshStats();
    }
}
