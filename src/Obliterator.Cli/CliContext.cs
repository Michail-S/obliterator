using Obliterator.Cli.Terminal;
using Obliterator.Core;
using Obliterator.Core.Settings;
using Obliterator.Core.Trash;

namespace Obliterator.Cli;

/// <summary>Everything a command needs: the terminal, signals, settings and the bin. Settings and bin load on first use.</summary>
internal sealed class CliContext(ITerminal terminal, Signals signals, Func<SettingsStore>? storeFactory = null, Func<TrashBin>? binFactory = null)
{
    // Thread-safe: the banner reads the bin on a worker thread while the main thread carries on.
    private readonly Lazy<SettingsStore> _store = new(storeFactory ?? DefaultStore);
    private readonly Lazy<TrashBin> _bin = new(binFactory ?? TrashBin.ForCurrentPlatform);

    public ITerminal Term { get; } = terminal;
    public Signals Signals { get; } = signals;

    /// <summary>Shared with the desktop app. OBLITERATOR_CONFIG_DIR points the command line elsewhere (services, tests).</summary>
    public SettingsStore Store => _store.Value;

    public TrashBin Bin => _bin.Value;

    public static string? ConfigDirOverride =>
        Environment.GetEnvironmentVariable("OBLITERATOR_CONFIG_DIR") is { Length: > 0 } dir ? Path.GetFullPath(dir) : null;

    private static SettingsStore DefaultStore() => new(ConfigDirOverride);

    /// <summary>
    /// Re-reads the settings, applies <paramref name="change"/> and saves. The desktop app may have saved since this
    /// process loaded them, and saving a stale copy would undo that. Returns false if the file couldn't be written.
    /// </summary>
    public bool UpdateSettings(Action<AppSettings> change)
    {
        Store.ReloadSettings();
        return Store.Update(change);
    }

    /// <summary>Adds a run to the activity log (counts and sizes only, never names).</summary>
    public void Record(string source, string method, ShredReport report) => Store.Record(new ActivityEntry
    {
        WhenUtc = DateTime.UtcNow, Source = source, Method = method,
        Files = report.FilesShredded + report.FilesDeletedOnly, Bytes = report.BytesShredded,
        Errors = report.ErrorCount, Seconds = report.Elapsed.TotalSeconds,
    });

    public void Line(string text = "") => Term.Out.WriteLine(text);

    public void Error(string message) => Term.Err.WriteLine(Theme.Bad(Theme.Bold("error:")) + " " + message);

    public void Warning(string message) => Term.Err.WriteLine(Theme.Caution(Theme.Bold("warning:")) + " " + message);

    public void Hint(string message) => Term.Err.WriteLine(Theme.Dim(message));
}
