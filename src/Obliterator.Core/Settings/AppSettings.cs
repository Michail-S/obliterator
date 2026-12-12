using System.Text.Json;
using System.Text.Json.Serialization;

namespace Obliterator.Core.Settings;

public enum TrashMode { Off, Instant, OlderThan, Interval }
public enum TimeUnitKind { Minutes, Hours, Days }

public sealed class AppSettings
{
    public string MethodId { get; set; } = WipeMethods.Default.Id;
    public bool Verify { get; set; } = true;
    public bool ZeroFinish { get; set; }
    public int RenamePasses { get; set; } = 3;
    public bool ConfirmBeforeShred { get; set; } = true;

    public TrashMode TrashMode { get; set; } = TrashMode.Off;
    public int TrashAmount { get; set; } = 7;
    public TimeUnitKind TrashUnit { get; set; } = TimeUnitKind.Days;
    public DateTime? InstantModeSinceUtc { get; set; }
    public DateTime? LastIntervalRunUtc { get; set; }
    public string TrashMethodId { get; set; } = WipeMethods.Default.Id;

    public bool RunInBackground { get; set; } = true;
    public bool StartAtLogin { get; set; }
    public bool ContextMenu { get; set; }
    public bool ShowNotifications { get; set; } = true;

    /// <summary>system | light | dark</summary>
    public string Theme { get; set; } = "dark";
    public bool OnboardingDone { get; set; }
    public bool ShowSplash { get; set; } = true;

    /// <summary>
    /// The executable the user chose to run without installing. Only that copy stops asking: a newly
    /// downloaded one (a different path) offers to install again.
    /// </summary>
    public string? InstallDeclinedFor { get; set; }

    /// <summary>Results of the last engine self-test and throughput measurement (used for time estimates).</summary>
    public SelfTestResult? LastSelfTest { get; set; }
    public EngineBenchmark? Benchmark { get; set; }

    [JsonIgnore] public WipeMethod Method => WipeMethods.FromId(MethodId);
    [JsonIgnore] public WipeMethod TrashMethod => WipeMethods.FromId(TrashMethodId);

    public TimeSpan TrashSpan() => SpanOf(TrashAmount, TrashUnit);

    public static TimeSpan SpanOf(int amount, TimeUnitKind unit) => unit switch
    {
        TimeUnitKind.Minutes => TimeSpan.FromMinutes(Math.Max(1, amount)),
        TimeUnitKind.Hours => TimeSpan.FromHours(Math.Max(1, amount)),
        _ => TimeSpan.FromDays(Math.Max(1, amount)),
    };

    /// <summary>
    /// Switches the trash autopilot mode. Entering instant mode records when, so items that were already in
    /// the bin are left alone; entering interval mode waits one full interval before its first run.
    /// </summary>
    public void SetTrashMode(TrashMode mode, DateTime nowUtc)
    {
        if (mode == TrashMode.Instant && TrashMode != TrashMode.Instant) InstantModeSinceUtc = nowUtc;
        if (mode == TrashMode.Interval && TrashMode != TrashMode.Interval) LastIntervalRunUtc = nowUtc;
        TrashMode = mode;
    }

    public ShredOptions ToShredOptions() => new() { Method = Method, Verify = Verify, ZeroFinish = ZeroFinish, RenamePasses = Math.Clamp(RenamePasses, 0, 35) };
    public ShredOptions ToTrashOptions() => new() { Method = TrashMethod, Verify = Verify, ZeroFinish = ZeroFinish, RenamePasses = Math.Clamp(RenamePasses, 0, 35) };
}

/// <summary>Privacy-preserving activity log: counts and sizes only, never file names.</summary>
public sealed class ActivityLog
{
    public long TotalBytes { get; set; }
    public long TotalFiles { get; set; }
    public int TotalRuns { get; set; }
    public List<ActivityEntry> Recent { get; set; } = new();

    public void Record(ActivityEntry e)
    {
        TotalBytes += e.Bytes;
        TotalFiles += e.Files;
        TotalRuns++;
        Recent.Insert(0, e);
        if (Recent.Count > 50) Recent.RemoveRange(50, Recent.Count - 50);
    }
}

public sealed class ActivityEntry
{
    public DateTime WhenUtc { get; set; }
    public string Source { get; set; } = "";
    public string Method { get; set; } = "";
    public int Files { get; set; }
    public long Bytes { get; set; }
    public int Errors { get; set; }
    public double Seconds { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(ActivityLog))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;

/// <summary>Loads and saves JSON state atomically in the per-user config directory.</summary>
public sealed class SettingsStore
{
    private readonly object _lock = new();
    public string Directory { get; }
    public string SettingsPath => Path.Combine(Directory, "settings.json");
    private string ActivityPath => Path.Combine(Directory, "activity.json");

    public AppSettings Settings { get; private set; }
    public ActivityLog Activity { get; private set; }

    public event Action? Changed;

    public SettingsStore(string? directory = null)
    {
        Directory = directory ?? DefaultDirectory();
        System.IO.Directory.CreateDirectory(Directory);
        Settings = Load(SettingsPath, SettingsJsonContext.Default.AppSettings) ?? new AppSettings();
        Activity = Load(ActivityPath, SettingsJsonContext.Default.ActivityLog) ?? new ActivityLog();
    }

    public static string DefaultDirectory()
    {
        if (OperatingSystem.IsWindows())
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Obliterator");
        string cfg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } x
            ? x : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        return Path.Combine(cfg, "obliterator");
    }

    /// <returns>False if the file couldn't be written; the settings in memory keep the change either way.</returns>
    public bool Save()
    {
        bool saved;
        lock (_lock) saved = Write(SettingsPath, Settings, SettingsJsonContext.Default.AppSettings);
        Changed?.Invoke();
        return saved;
    }

    /// <inheritdoc cref="Save"/>
    public bool Update(Action<AppSettings> change)
    {
        lock (_lock) change(Settings);
        return Save();
    }

    public void Record(ActivityEntry entry)
    {
        lock (_lock)
        {
            // Re-read first: another process (e.g. a command-line run) may have recorded since the last load.
            Activity = Load(ActivityPath, SettingsJsonContext.Default.ActivityLog) ?? Activity;
            Activity.Record(entry);
            Write(ActivityPath, Activity, SettingsJsonContext.Default.ActivityLog);
        }
        Changed?.Invoke();
    }

    public void ReloadActivity()
    {
        lock (_lock) Activity = Load(ActivityPath, SettingsJsonContext.Default.ActivityLog) ?? Activity;
    }

    public void ReloadSettings()
    {
        lock (_lock) Settings = Load(SettingsPath, SettingsJsonContext.Default.AppSettings) ?? Settings;
    }

    private static T? Load<T>(string path, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info) where T : class
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonSerializer.Deserialize(s, info);
        }
        catch { return null; }
    }

    private static bool Write<T>(string path, T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info)
    {
        string tmp = path + "." + Environment.ProcessId + ".tmp";
        try
        {
            using (var s = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(s, value, info);
            File.Move(tmp, path, overwrite: true);
            return true;
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
            return false;
        }
    }
}
