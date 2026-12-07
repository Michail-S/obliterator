using CommunityToolkit.Mvvm.ComponentModel;
using Obliterator.Core;

namespace Obliterator.App.ViewModels;

public sealed partial class MethodOption : ObservableObject
{
    public WipeMethod Method { get; }
    public string Id => Method.Id;
    public string Name => Method.Name;
    public string Passes => Method.ShortName;
    public string Description => Method.Description;
    public bool IsRecommended => Method == WipeMethods.Default;
    public string Level => Method.Level.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public string LevelName => Method.LevelName;
    public string Protects => Method.Protects;
    public string Equivalent => Method.Equivalent;
    private string DefaultTimeFactor => Method.PassCount == 1 ? "fastest" : $"≈ {Method.PassCount}× time";

    /// <summary>Measured time estimate (per GB, or for the current queue), or a relative factor before the first benchmark.</summary>
    [ObservableProperty] private string _timeFactor = "";

    public void UpdateEstimate(long queueBytes, bool zeroFinish, bool verify, EngineBenchmark? bench)
    {
        if (bench is null || bench.DiskWriteBytesPerSecond <= 0) { TimeFactor = DefaultTimeFactor; return; }
        if (queueBytes <= 0)
            TimeFactor = $"≈ {Eta(EngineDiagnostics.Estimate(1L << 30, Method, zeroFinish, verify, bench))} / GB";
        else
            TimeFactor = $"≈ {Eta(EngineDiagnostics.Estimate(queueBytes, Method, zeroFinish, verify, bench))}";
    }

    private static string Eta(TimeSpan t) => t.TotalSeconds < 1 ? "< 1 s" : Format.Duration(t);

    // The six level bars next to each method.
    public bool Bar1 => Method.Level >= 1;
    public bool Bar2 => Method.Level >= 2;
    public bool Bar3 => Method.Level >= 3;
    public bool Bar4 => Method.Level >= 4;
    public bool Bar5 => Method.Level >= 5;
    public bool Bar6 => Method.Level >= 6;

    [ObservableProperty] private bool _isSelected;

    public MethodOption(WipeMethod method, bool selected)
    {
        Method = method;
        _isSelected = selected;
        _timeFactor = DefaultTimeFactor;
    }

    public static List<MethodOption> CreateAll(string selectedId) =>
        WipeMethods.All.Select(m => new MethodOption(m, m.Id == WipeMethods.FromId(selectedId).Id)).ToList();
}

public sealed class QueueItem
{
    public required string Path { get; init; }
    public required string Name { get; init; }
    public required string Location { get; init; }
    public required bool IsFolder { get; init; }
    public long Bytes { get; init; }
    public int Files { get; init; }
    public string Detail => IsFolder ? $"{Format.Count(Files, "file")} · {Format.Bytes(Bytes)}" : Format.Bytes(Bytes);
}

public sealed class IssueRow
{
    public required string Name { get; init; }
    public required string Message { get; init; }
    public required bool IsError { get; init; }
}

public sealed class ActivityRow
{
    public required string Title { get; init; }
    public required string Detail { get; init; }
    public required string When { get; init; }
    public bool HasErrors { get; init; }
}
