using System.Diagnostics;

namespace Obliterator.App.Services;

/// <summary>
/// Runs the start-up steps in order and exposes live progress for the splash screen.
/// When pacing is on, quick steps are held on screen for a minimum time so their name is
/// readable instead of flashing past.
/// </summary>
internal sealed class StartupRunner
{
    private sealed record Step(string Label, double Weight, int MinMilliseconds, Func<Task> Work);

    private readonly List<Step> _steps = new();
    private readonly Stopwatch _stepClock = new();
    private double _completedWeight;
    private int _current = -1;

    public string Status { get; private set; } = "Initializing…";
    public event Action<string>? StatusChanged;
    public TimeSpan Elapsed => _total.Elapsed;
    private readonly Stopwatch _total = new();

    /// <summary>
    /// Adds a step. <paramref name="work"/> starts on the calling (UI) thread and stores its own
    /// results; the splash only shows <paramref name="label"/>.
    /// </summary>
    public StartupRunner Add(string label, double weight, int minMilliseconds, Func<Task> work)
    {
        _steps.Add(new Step(label, weight, minMilliseconds, work));
        return this;
    }

    /// <summary>
    /// 0–1 progress including a smooth estimate inside the running step (capped below its end,
    /// so the bar never claims a step finished before it did).
    /// </summary>
    public double Fraction
    {
        get
        {
            double total = _steps.Sum(s => s.Weight);
            if (total <= 0) return 1;
            double done = _completedWeight;
            if (_current >= 0 && _current < _steps.Count)
            {
                var step = _steps[_current];
                double t = _stepClock.Elapsed.TotalMilliseconds / Math.Max(step.MinMilliseconds, 1);
                done += step.Weight * Math.Min(0.9, 1 - Math.Exp(-1.6 * t));
            }
            return Math.Clamp(done / total, 0, 1);
        }
    }

    public async Task RunAsync(bool paced)
    {
        _total.Start();
        for (int i = 0; i < _steps.Count; i++)
        {
            var step = _steps[i];
            _current = i;
            _stepClock.Restart();
            SetStatus(step.Label + "…");
            try { await step.Work(); }
            catch { /* a failed check shows up in Preferences; start-up carries on */ }
            if (paced)
            {
                int remaining = step.MinMilliseconds - (int)_stepClock.ElapsedMilliseconds;
                if (remaining > 0) await Task.Delay(remaining);
            }
            _completedWeight += step.Weight;
        }
        _current = _steps.Count;
        _total.Stop();
    }

    private void SetStatus(string text)
    {
        Status = text;
        StatusChanged?.Invoke(text);
    }
}
