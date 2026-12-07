using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Obliterator.App.Services;
using Obliterator.Core;

namespace Obliterator.App.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly AppServices _services;
    private bool _loading;

    public List<MethodOption> Methods { get; }
    public string[] Themes { get; } = ["Match system", "Light", "Dark"];

    [ObservableProperty] private MethodOption? _defaultMethod;
    [ObservableProperty] private bool _verify;
    [ObservableProperty] private bool _confirm;
    [ObservableProperty] private decimal _renamePasses;
    [ObservableProperty] private int _themeIndex;
    [ObservableProperty] private bool _showSplash;

    // Engine health
    [ObservableProperty] private string _selfTestTitle = "";
    [ObservableProperty] private string _selfTestDetail = "";
    [ObservableProperty] private bool _selfTestOk;
    [ObservableProperty] private bool _selfTestFailed;
    [ObservableProperty] private string _diskSpeed = "—";
    [ObservableProperty] private string _rngSpeed = "—";
    [ObservableProperty] private string _startupLine = "";
    [ObservableProperty] private string _rngQuality = "—";
    [ObservableProperty] private string _fingerprint = "computed at start-up";
    [ObservableProperty] private string _syncFoldersText = "";
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(RunChecksCommand))] private bool _checking;

    public string Version => Brand.Version;
    public string ProductName => Brand.Name;
    public string DataFolder => _services.Store.Directory;

    public event Action? MethodChanged;

    /// <summary>Raised when the user asks to see the first-run setup again.</summary>
    public event Action? IntroductionRequested;

    internal SettingsViewModel(AppServices services)
    {
        _services = services;
        Methods = MethodOption.CreateAll(services.Store.Settings.MethodId);
        services.HealthChanged += () => Avalonia.Threading.Dispatcher.UIThread.Post(LoadHealth);
        Load();
    }

    public void Load()
    {
        _loading = true;
        var s = _services.Store.Settings;
        DefaultMethod = Methods.FirstOrDefault(m => m.Id == s.Method.Id) ?? Methods[0];
        Verify = s.Verify;
        Confirm = s.ConfirmBeforeShred;
        RenamePasses = s.RenamePasses;
        ThemeIndex = s.Theme switch { "light" => 1, "dark" => 2, _ => 0 };
        ShowSplash = s.ShowSplash;
        _loading = false;
        LoadHealth();
    }

    private void LoadHealth()
    {
        var t = _services.SelfTest;
        SelfTestOk = t?.Passed == true;
        SelfTestFailed = t is { Passed: false };
        SelfTestTitle = t is null ? "Not run yet" : t.Passed ? "Passed" : "Failed";
        SelfTestDetail = t is null
            ? "Runs at start-up: overwrites a probe file, checks every byte, then shreds it."
            : $"{(t.Passed ? t.Summary : t.Summary.Replace("Self-test failed: ", ""))} · {Format.Ago(t.WhenUtc)} · {Format.Duration(t.Elapsed)}";
        var b = _services.Benchmark;
        DiskSpeed = b is null ? "—" : Format.Rate(b.DiskWriteBytesPerSecond);
        RngSpeed = b is null ? "—" : Format.Rate(b.RandomBytesPerSecond);
        StartupLine = _services.StartupTime is { } st ? $"Last start-up checks took {Format.Duration(st)}." : "";
        if (_services.RngHealth is { } r)
            RngQuality = r.Passed ? $"Passed · {r.Samples - r.FailedSamples}/{r.Samples} FIPS samples, χ² {r.ChiSquare:0}" : $"Failed · {r.FailedSamples}/{r.Samples} samples, χ² {r.ChiSquare:0}";
        if (_services.ExecutableSha256 is { } h) Fingerprint = h;
        SyncFoldersText = _services.SyncFolders.Count == 0
            ? "No cloud-synced folders found."
            : "Warns before shredding inside cloud-synced folders: " + string.Join(", ", _services.SyncFolders.Select(f => f.Provider).Distinct()) + ".";
    }

    private bool CanRunChecks() => !Checking;

    [RelayCommand(CanExecute = nameof(CanRunChecks))]
    private async Task RunChecksAsync()
    {
        Checking = true;
        SelfTestTitle = "Running…";
        try
        {
            _services.SetSelfTest(await EngineDiagnostics.RunSelfTestAsync());
            _services.SetBenchmark(await EngineDiagnostics.MeasureThroughputAsync());
        }
        catch (Exception)
        {
            // The self-test reports its own failures; the speed measurement throws on I/O errors
            // (e.g. a full temp drive), which would otherwise crash the app through the command.
            // The previous measurement is kept.
        }
        finally
        {
            Checking = false;
            LoadHealth();
        }
    }

    [RelayCommand]
    private void ShowIntroduction() => IntroductionRequested?.Invoke();

    partial void OnDefaultMethodChanged(MethodOption? value)
    {
        if (_loading || value is null) return;
        _services.Store.Update(s => s.MethodId = value.Id);
        MethodChanged?.Invoke();
    }

    partial void OnVerifyChanged(bool value) { if (!_loading) _services.Store.Update(s => s.Verify = value); }
    partial void OnConfirmChanged(bool value) { if (!_loading) _services.Store.Update(s => s.ConfirmBeforeShred = value); }
    partial void OnRenamePassesChanged(decimal value) { if (!_loading) _services.Store.Update(s => s.RenamePasses = (int)Math.Clamp(value, 0, 35)); }
    partial void OnShowSplashChanged(bool value) { if (!_loading) _services.Store.Update(s => s.ShowSplash = value); }

    partial void OnThemeIndexChanged(int value)
    {
        if (_loading) return;
        string theme = value switch { 1 => "light", 2 => "dark", _ => "system" };
        _services.Store.Update(s => s.Theme = theme);
        App.Current?.ApplyTheme(theme);
    }
}
