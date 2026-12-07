using Obliterator.Core;
using Obliterator.Core.Integration;
using Obliterator.Core.Settings;
using Obliterator.Core.Trash;

namespace Obliterator.App.Services;

/// <summary>Process-wide services shared by the window, tray and quick-shred dialogs.</summary>
internal sealed class AppServices : IDisposable
{
    public SettingsStore Store { get; } = new();
    public TrashBin Bin { get; } = TrashBin.ForCurrentPlatform();
    public SystemIntegration Integration { get; } = SystemIntegration.ForCurrentPlatform();
    public TrashAutopilot Autopilot { get; }

    /// <summary>Number of running shreds and free-space wipes; the app doesn't quit while it is above zero.</summary>
    public int ActiveOperations;

    /// <summary>Raised after <see cref="EndOperation"/>, on the thread that called it.</summary>
    public event Action? OperationEnded;

    public void BeginOperation() => Interlocked.Increment(ref ActiveOperations);

    public void EndOperation()
    {
        Interlocked.Decrement(ref ActiveOperations);
        OperationEnded?.Invoke();
    }

    // ---- Filled in by the start-up checks; the self-test and benchmark are also persisted between runs ----
    public SelfTestResult? SelfTest { get; private set; }
    public EngineBenchmark? Benchmark { get; private set; }
    public IReadOnlyList<DriveSnapshot>? Drives { get; set; }
    /// <summary>SHA-256 of the running executable, so users can compare it with the published hash.</summary>
    public string? ExecutableSha256 { get; set; }
    public RandomHealth.Result? RngHealth { get; set; }
    /// <summary>Cloud-synced folders; shredding inside them triggers a warning.</summary>
    public IReadOnlyList<SyncFolders.SyncFolder> SyncFolders { get; set; } = [];
    public TimeSpan? StartupTime
    {
        get => _startupTime;
        set { _startupTime = value; HealthChanged?.Invoke(); }
    }
    private TimeSpan? _startupTime;

    /// <summary>Raised (on any thread) when self-test / benchmark results change.</summary>
    public event Action? HealthChanged;

    public AppServices()
    {
        Autopilot = new TrashAutopilot(Bin, Store);
        SelfTest = Store.Settings.LastSelfTest;
        Benchmark = Store.Settings.Benchmark;
    }

    public void SetSelfTest(SelfTestResult result)
    {
        SelfTest = result;
        Store.Update(s => s.LastSelfTest = result);
        HealthChanged?.Invoke();
    }

    public void SetBenchmark(EngineBenchmark bench)
    {
        Benchmark = bench;
        Store.Update(s => s.Benchmark = bench);
        HealthChanged?.Invoke();
    }

    /// <summary>The executable the shell integrations should point at.</summary>
    public string IntegrationTarget =>
        Integration.IsInstalled ? Integration.InstallPath : SystemIntegration.CurrentExecutable;

    public void Dispose() => Autopilot.Dispose();
}
