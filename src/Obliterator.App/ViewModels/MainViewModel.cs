using CommunityToolkit.Mvvm.ComponentModel;
using Obliterator.App.Services;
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

    /// <summary>The first-run setup while it is showing. It covers the whole window below the app bar.</summary>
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
        services.Store.Changed += () => Avalonia.Threading.Dispatcher.UIThread.Post(UpdateBadge);
        services.HealthChanged += () => Avalonia.Threading.Dispatcher.UIThread.Post(UpdateEngineStatus);
        UpdateBadge();
        UpdateEngineStatus();
        CurrentPage = Shred;
    }

    /// <summary>Shows the first-run setup over the window; does nothing if it is already showing.</summary>
    public void StartOnboarding()
    {
        if (Onboarding is not null) return;
        var setup = new OnboardingViewModel(_services);
        setup.Closed += () =>
        {
            Onboarding = null;
            // The setup writes the same settings these pages edit; show them as they are now.
            Settings.Load();
            Autopilot.LoadFromSettings();
            Integrations.Load();
            Shred.SyncMethodFromSettings();
            Page = Page.Shred;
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
