using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Obliterator.App.Services;
using Obliterator.App.ViewModels;
using Obliterator.App.Views;
using Obliterator.Core;
using Obliterator.Core.Integration;

namespace Obliterator.App;

public partial class App : Application
{
    internal static SingleInstance? Instance { get; set; }
    public static new App? Current => Application.Current as App;

    internal AppServices Services { get; private set; } = null!;
    private IClassicDesktopStyleApplicationLifetime? _desktop;
    private MainWindow? _main;
    private MainViewModel? _mainVm;
    private TrayIcon? _tray;
    /// <summary>The quick-shred window that still accepts more paths (or null).</summary>
    private QuickShredWindow? _quick;
    /// <summary>All open quick-shred windows, including ones already shredding or showing a result.</summary>
    private int _openQuickWindows;
    private readonly List<string> _pendingShred = new();
    /// <summary>Paths sent by another launch while the splash was showing, for the main window's queue.</summary>
    private readonly List<string> _pendingAdd = new();
    private DispatcherTimer? _shredBatchTimer;
    private bool _backgroundMode;
    private bool _checksStarted;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        Services = new AppServices();
        ApplyTheme(Services.Store.Settings.Theme);

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _desktop = desktop;
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            desktop.Exit += (_, _) => { Services.Dispose(); Instance?.Dispose(); };

            var launch = Program.Launch;
            _backgroundMode = launch.Background;

            Services.Autopilot.Completed += (report, items, bytes) => Dispatcher.UIThread.Post(() =>
            {
                if (_tray is not null)
                    _tray.ToolTipText = $"{Brand.Name} — autopilot shredded {Format.Count(items, "item")} ({Format.Bytes(bytes)}) {DateTime.Now:t}";
                _mainVm?.Shred.RefreshStats();
            });
            // A shred that outlived its window may be the last thing keeping the app open.
            Services.OperationEnded += () => Dispatcher.UIThread.Post(MaybeExit);

            Instance?.SetHandler(lines => Dispatcher.UIThread.Post(() => OnRemoteMessage(lines)));

            bool interactive = !launch.Background && !(launch.QuickShred && launch.ShredPaths.Count > 0);
            // After a hand-over the user has just watched the other copy's splash; don't make them sit through another.
            if (interactive && Services.Store.Settings.ShowSplash && launch.HandoverFrom is null)
            {
                _ = StartWithSplashAsync(launch.ShredPaths);
            }
            else
            {
                StartAutopilot();
                if (!interactive && launch.QuickShred)
                    QueueQuickShred(launch.ShredPaths);
                else if (interactive)
                {
                    ShowMain(); // also starts the checks, without the splash
                    if (launch.ShredPaths.Count > 0) _ = _mainVm!.Shred.AddPathsAsync(launch.ShredPaths);
                }
                else
                {
                    // Login/background start: the checks wait until the window is first opened; only make
                    // sure the context menu and autostart entries still point at an existing executable.
                    _ = Task.Run(() => { try { Services.Integration.RepairMovedTargets(Services.IntegrationTarget); } catch { } });
                }
            }
            UpdateTray();
        }
        base.OnFrameworkInitializationCompleted();
    }

    private SplashWindow? _splash;

    private async Task StartWithSplashAsync(IReadOnlyList<string> dropPaths)
    {
        _checksStarted = true;
        var runner = BuildStartup(includeWorkspace: true);
        _splash = new SplashWindow();
        _splash.Attach(runner);
        _splash.Show();
        try
        {
            await runner.RunAsync(paced: true);
        }
        finally
        {
            Services.StartupTime = runner.Elapsed;
            var splash = _splash;
            await splash.CompleteAsync(); // fill the bar and hold it briefly
            _splash = null;
            ShowMain();
            var add = dropPaths.Concat(_pendingAdd).ToList();
            _pendingAdd.Clear();
            if (add.Count > 0) _ = _mainVm!.Shred.AddPathsAsync(add);
            splash.Close();
        }
    }

    /// <summary>
    /// The start-up checks. Each step stores its result in <see cref="AppServices"/> (shown in
    /// Preferences); <paramref name="includeWorkspace"/> adds the steps that prepare the main window.
    /// </summary>
    private StartupRunner BuildStartup(bool includeWorkspace)
    {
        var s = Services;
        string binName = OperatingSystem.IsWindows() ? "Recycle Bin" : "Trash";
        var runner = new StartupRunner();

        runner.Add("Initializing preferences", 1, 200, () =>
            Task.Run(() => { s.Store.ReloadSettings(); s.Store.ReloadActivity(); }));

        runner.Add("Initializing integrity check", 1.5, 380, async () =>
            s.ExecutableSha256 = await Maintenance.Sha256Async(SystemIntegration.CurrentExecutable));

        runner.Add("Initializing shred engine", 3, 440, async () =>
            s.SetSelfTest(await EngineDiagnostics.RunSelfTestAsync()));

        runner.Add("Initializing random generator", 1.5, 380, async () =>
            s.RngHealth = await Task.Run(() => RandomHealth.Run()));

        runner.Add("Initializing performance profile", 3, 440, async () =>
            s.SetBenchmark(await EngineDiagnostics.MeasureThroughputAsync()));

        if (includeWorkspace)
        {
            runner.Add("Initializing drives", 1.5, 300, async () =>
                s.Drives = await Task.Run(DriveScanner.Scan));

            // The first Recycle Bin / Trash enumeration in a process is the slow one (shell COM
            // start-up on Windows); doing it here keeps the Autopilot page from stalling later.
            runner.Add($"Initializing {binName}", 1.5, 300, () =>
                Task.Run(() => s.Bin.GetItems()));
        }

        runner.Add("Initializing cleanup", 1.5, 300, () => Task.Run(() =>
        {
            var dirs = new List<string> { Path.GetTempPath() };
            dirs.AddRange((s.Drives ?? []).Select(d => d.Root));
            if (!OperatingSystem.IsWindows())
                dirs.AddRange([Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "/var/tmp", "/tmp"]);
            string install = s.Integration.InstallPath, self = SystemIntegration.CurrentExecutable;
            // ".old" / ".new" copies are left behind when Install() replaced a copy that was running.
            Maintenance.CleanLeftovers(dirs, [install + ".old", install + ".new", self + ".old"], TimeSpan.FromMinutes(15));
        }));

        runner.Add("Initializing cloud folders", 1, 300, async () =>
            s.SyncFolders = await Task.Run(SyncFolders.Detect));

        runner.Add("Initializing shell integration", 1, 240, () =>
            Task.Run(() => s.Integration.RepairMovedTargets(s.IntegrationTarget)));

        if (includeWorkspace)
        {
            runner.Add("Initializing autopilot", 1, 220, () =>
            {
                StartAutopilot();
                return Task.CompletedTask;
            });

            runner.Add("Initializing interface", 2, 380, async () =>
            {
                // Build every page once to warm up their templates, styles and bindings, so the
                // first visit to each page doesn't stall.
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    Control[] pages = [new ShredView(), new AutopilotView(), new FreeSpaceView(), new IntegrationsView(), new SettingsView()];
                    foreach (var page in pages) page.Measure(new Size(940, 700));
                }, DispatcherPriority.Background);
            });

            runner.Add("Initializing workspace", 2, 300, async () =>
                await Dispatcher.UIThread.InvokeAsync(EnsureMain, DispatcherPriority.Background));
        }
        return runner;
    }

    /// <summary>
    /// Only the primary instance runs the autopilot, so the bin is never processed twice. A second
    /// instance exists only when the first one stopped answering on the pipe.
    /// </summary>
    private void StartAutopilot()
    {
        if (Instance?.IsPrimary != false) Services.Autopilot.Start();
    }

    /// <summary>Runs the start-up checks once, without the splash, if they haven't run yet.</summary>
    private void EnsureStartupChecks()
    {
        if (_checksStarted) return;
        _checksStarted = true;
        _ = BuildStartup(includeWorkspace: false).RunAsync(paced: false);
    }

    /// <summary>
    /// Adds or removes the tray icon: it is shown whenever the app keeps running after its window
    /// closes (started with --background, or "Keep running in the tray" is on).
    /// </summary>
    public void UpdateTray()
    {
        bool want = _backgroundMode || Services.Store.Settings.RunInBackground;
        if (want && _tray is null)
        {
            _tray = new TrayIcon
            {
                Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://Obliterator/Assets/obliterator-tray.png"))),
                ToolTipText = "Obliterator",
                Menu = BuildTrayMenu(),
            };
            _tray.Clicked += (_, _) => ShowMain();
            TrayIcon.SetIcons(this, [_tray]);
        }
        else if (!want && _tray is not null)
        {
            _tray.IsVisible = false;
            _tray.Dispose();
            _tray = null;
            TrayIcon.SetIcons(this, []);
        }
    }

    private NativeMenu BuildTrayMenu()
    {
        var open = new NativeMenuItem($"Open {Brand.Name}");
        open.Click += (_, _) => ShowMain();
        var shredBin = new NativeMenuItem(OperatingSystem.IsWindows() ? "Shred Recycle Bin now…" : "Shred Trash now…");
        shredBin.Click += (_, _) =>
        {
            ShowMain();
            if (_mainVm is null || _splash is not null) return;
            _mainVm.Page = Page.Autopilot;
            // ExecuteAsync skips the command's own "already running" check, so ask first: otherwise
            // a second confirmation and a second concurrent shred could start.
            var command = _mainVm.Autopilot.ShredNowCommand;
            if (command.CanExecute(null)) _ = command.ExecuteAsync(null);
        };
        var quit = new NativeMenuItem("Quit");
        quit.Click += async (_, _) =>
        {
            if (Services.ActiveOperations > 0)
            {
                ShowMain();
                if (_main is not null && !await ConfirmDialog.ShowAsync(_main, "Stop shredding and quit?",
                        "A shred or free-space wipe is still running. Quitting stops it part-way: the item in progress " +
                        "may be left partly overwritten and the rest are not touched.", "Quit"))
                    return;
            }
            Quit();
        };
        var menu = new NativeMenu();
        menu.Items.Add(open);
        menu.Items.Add(shredBin);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(quit);
        return menu;
    }

    public void ShowMain()
    {
        if (_splash is not null) return; // the splash hands over to the main window when it's done
        EnsureStartupChecks();
        EnsureMain();
        _main!.Show();
        if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
        _main.Activate();
    }

    private void EnsureMain()
    {
        if (_main is null)
        {
            _mainVm ??= new MainViewModel(Services);
            // The install offer and the setup open with the window until they've been dealt with. If the window
            // was closed half-way to the tray, the view model still holds them and they reopen where they were left.
            _mainVm.StartFirstRun();
            _main = new MainWindow { DataContext = _mainVm };
            _main.Closing += (_, e) =>
            {
                if (_backgroundMode || Services.Store.Settings.RunInBackground)
                {
                    // Keep running in the tray for the autopilot; the window is rebuilt on demand.
                    _main = null;
                }
            };
            _main.Closed += (_, _) =>
            {
                _main = null;
                MaybeExit();
            };
        }
    }

    private void OnRemoteMessage(IReadOnlyList<string> lines)
    {
        var shred = new List<string>();
        var add = new List<string>();
        foreach (var line in lines)
        {
            if (line == "SHOW") ShowMain();
            else if (line == "QUIT") Quit();
            else if (SingleInstance.TryParsePathMessage(line, out var path, out bool quick)) (quick ? shred : add).Add(path);
        }
        if (shred.Count > 0) QueueQuickShred(shred);
        if (add.Count > 0) AddToMainQueue(add);
    }

    /// <summary>Opens the main window on the Home page with <paramref name="paths"/> in the queue.</summary>
    private void AddToMainQueue(IReadOnlyList<string> paths)
    {
        if (_splash is not null)
        {
            _pendingAdd.AddRange(paths); // added when the splash hands over to the main window
            return;
        }
        ShowMain();
        _mainVm!.Page = Page.Shred;
        _ = _mainVm.Shred.AddPathsAsync(paths);
    }

    /// <summary>
    /// Explorer launches one process per selected item; collect them for a moment so the
    /// user gets a single confirmation for the whole selection.
    /// </summary>
    private void QueueQuickShred(IEnumerable<string> paths)
    {
        if (_quick is not null && _quick.TryAddPaths(paths)) return;
        _pendingShred.AddRange(paths);
        _shredBatchTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(450), DispatcherPriority.Normal, (_, _) =>
        {
            _shredBatchTimer!.Stop();
            var batch = _pendingShred.Distinct().ToList();
            _pendingShred.Clear();
            if (batch.Count == 0) return;
            if (_quick is not null && _quick.TryAddPaths(batch)) return;
            // _quick may still point at a window that is already shredding; it stays open on its own.
            var window = new QuickShredWindow(Services, batch);
            _quick = window;
            _openQuickWindows++;
            window.Closed += (_, _) =>
            {
                _openQuickWindows--;
                if (_quick == window) _quick = null;
                _mainVm?.Shred.RefreshStats();
                MaybeExit();
            };
            window.Show();
            window.Activate();
        });
        _shredBatchTimer.Stop();
        _shredBatchTimer.Start();
    }

    private void MaybeExit()
    {
        if (_splash is not null || _main is not null || _openQuickWindows > 0 || _pendingShred.Count > 0) return;
        if (_backgroundMode || Services.Store.Settings.RunInBackground) return;
        if (Services.ActiveOperations > 0) return;
        Quit();
    }

    public void Quit()
    {
        if (_tray is not null) { _tray.IsVisible = false; _tray.Dispose(); _tray = null; }
        _desktop?.Shutdown();
    }

    /// <summary>
    /// Replaces this process with <paramref name="exe"/> (the installed copy). Throws if it can't be started,
    /// in which case this process keeps running.
    /// </summary>
    public void HandOverTo(string exe)
    {
        if (Services.ActiveOperations > 0)
            throw new InvalidOperationException("A shred is still running.");
        // Updating while the old version runs (see Program.OffersUpdate): ask it to quit so the new one can take over.
        if (Instance is { IsPrimary: false }) SingleInstance.TrySend(["QUIT"]);
        Program.StartHandover(exe);
        Quit();
    }

    public void ApplyTheme(string theme) =>
        RequestedThemeVariant = theme switch { "light" => ThemeVariant.Light, "dark" => ThemeVariant.Dark, _ => ThemeVariant.Default };

    public static byte[]? LoadIconPng()
    {
        try
        {
            using var s = AssetLoader.Open(new Uri("avares://Obliterator/Assets/obliterator-256.png"));
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return ms.ToArray();
        }
        catch { return null; }
    }
}
