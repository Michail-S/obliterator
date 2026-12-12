using System.Diagnostics;
using System.Globalization;
using System.Text;
using Obliterator.Cli.Terminal;
using Obliterator.Core;

namespace Obliterator.Cli.UI;

/// <summary>The latest progress of a running operation, in the terms the display needs.</summary>
internal readonly record struct OperationState(
    double Fraction, long BytesDone, long BytesTotal, int ItemsDone, int ItemsTotal, double Rate, string? Phase, string? Item)
{
    public bool Started => Fraction > 0 || BytesDone > 0 || ItemsDone > 0;
}

/// <summary>
/// Collects progress from the engine's worker threads. Only the newest value is kept; the main thread draws
/// it on its own schedule, so a fast stream of reports never backs up behind a slow terminal.
/// </summary>
internal sealed class ProgressSink : IProgress<ShredProgress>, IProgress<FreeSpaceProgress>
{
    private readonly Lock _gate = new();
    private OperationState _state;

    public OperationState Latest { get { lock (_gate) return _state; } }

    public void Report(ShredProgress p)
    {
        lock (_gate) _state = new(p.Fraction, 0, 0, p.ItemsDone, p.ItemsTotal, p.BytesPerSecond, _state.Phase, p.CurrentItem);
    }

    public void Report(FreeSpaceProgress p)
    {
        lock (_gate) _state = new(p.Fraction, p.BytesDone, p.BytesTotal, 0, 0, p.BytesPerSecond, p.Phase, null);
    }

    public void Phase(string phase)
    {
        lock (_gate) _state = _state with { Phase = phase };
    }
}

/// <summary>
/// Runs engine work with a live progress display and orderly cancellation. Ctrl+C (and Esc in the interactive
/// shell) stops the work between writes; the display says so until the engine has finished cleaning up. Without
/// a terminal, a plain progress line is written every few seconds instead, which is what a log wants.
/// </summary>
internal static class Operation
{
    private static readonly TimeSpan PlainInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan FirstFrameDelay = TimeSpan.FromMilliseconds(150);

    public sealed record Options
    {
        /// <summary>Print nothing while running.</summary>
        public bool Quiet { get; init; }
        /// <summary>Esc and q stop the operation too (the interactive shell, where those keys mean "back").</summary>
        public bool KeysCancel { get; init; }
    }

    public static T Run<T>(CliContext ctx, string title, Func<ProgressSink, CancellationToken, Task<T>> work, Options? options = null)
    {
        options ??= new Options();
        var term = ctx.Term;
        var sink = new ProgressSink();
        var signalToken = ctx.Signals.BeginOperation();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(signalToken);
            var task = Task.Run(() => work(sink, cts.Token), CancellationToken.None);
            bool live = !options.Quiet && term.Ui is not null && term.Caps.CursorControl;
            var plainOut = options.Quiet ? null : term.Ui ?? term.Err;
            var region = live ? new LiveRegion(term, term.Ui!) : null;
            var clock = Stopwatch.StartNew();
            var nextPlain = PlainInterval;
            bool readKeys = options.KeysCancel && term.CanPrompt;
            if (live) term.SetCursorVisible(false);
            try
            {
                // Quick work finishes before anything is drawn, rather than flashing a frame.
                ((IAsyncResult)task).AsyncWaitHandle.WaitOne(FirstFrameDelay);
                while (!task.IsCompleted)
                {
                    var state = sink.Latest;
                    if (region is not null) region.Render(Frame(title, state, clock.Elapsed, cts.IsCancellationRequested, options.KeysCancel, term.Width));
                    else if (plainOut is not null && clock.Elapsed >= nextPlain)
                    {
                        plainOut.WriteLine(Plain(title, state, clock.Elapsed));
                        plainOut.Flush();
                        nextPlain += PlainInterval;
                    }

                    if (readKeys)
                    {
                        var key = term.ReadKey(Ui.Tick);
                        if (key.IsEscape || key.IsChar('q') || key.Event == KeyEvent.Interrupt) cts.Cancel();
                        // Closed input returns at once from then on; stop reading rather than spin. Not a reason to stop the work.
                        else if (key.Event == KeyEvent.EndOfInput) readKeys = false;
                    }
                    else ((IAsyncResult)task).AsyncWaitHandle.WaitOne(Ui.Tick);
                }
            }
            finally
            {
                region?.Clear();
                if (live) term.SetCursorVisible(true);
            }
            return task.GetAwaiter().GetResult();
        }
        finally
        {
            ctx.Signals.EndOperation();
        }
    }

    internal static List<string> Frame(string title, OperationState s, TimeSpan elapsed, bool stopping, bool keysCancel, int width)
    {
        var g = Theme.G;
        string spinner = g.Spinner[(int)(elapsed.TotalMilliseconds / 90) % g.Spinner.Length];
        var lines = new List<string>(4);

        string percent = (s.Fraction * 100).ToString("0", CultureInfo.InvariantCulture).PadLeft(3) + "%";
        int barWidth = Math.Min(40, width - Text.Width(title) - 16);
        string head = "  " + (stopping ? Theme.Caution(spinner) : Theme.Accented(spinner)) + " " + Theme.Bold(title);
        // In a narrow window the percentage alone says enough.
        if (s.Started) head += barWidth >= 6 ? "  " + Bar(s.Fraction, barWidth) + " " + percent : "  " + percent;
        lines.Add(head);

        var detail = new List<string>();
        if (!string.IsNullOrEmpty(s.Phase)) detail.Add(s.Phase);
        if (s.BytesTotal > 0) detail.Add($"{Format.Bytes(s.BytesDone)} of {Format.Bytes(s.BytesTotal)}");
        else if (s.ItemsTotal > 0) detail.Add($"{s.ItemsDone.ToString("N0", CultureInfo.InvariantCulture)} of {Format.Count(s.ItemsTotal, "item")}");
        if (s.Rate > 0) detail.Add(Format.Rate(s.Rate));
        if (Remaining(s, elapsed) is { } left) detail.Add(left + " left");
        else if (elapsed >= TimeSpan.FromSeconds(1)) detail.Add(Elapsed(elapsed));
        lines.Add("    " + Theme.Dim(string.Join(" " + g.Dot + " ", detail)));

        if (!string.IsNullOrEmpty(s.Item)) lines.Add("    " + Theme.Dim(Text.TruncateMiddle(Text.Safe(s.Item), Math.Max(10, width - 6))));
        lines.Add(stopping
            ? "    " + Theme.Caution("Stopping " + g.Ellipsis + " finishing the current write")
            : "    " + Theme.Dim(keysCancel ? "esc stop" : "ctrl+c stop"));
        return lines.ConvertAll(l => Text.Truncate(l, width - 1));
    }

    internal static string Plain(string title, OperationState s, TimeSpan elapsed)
    {
        var sb = new StringBuilder(title).Append(": ").Append((s.Fraction * 100).ToString("0", CultureInfo.InvariantCulture)).Append('%');
        if (s.BytesTotal > 0) sb.Append($", {Format.Bytes(s.BytesDone)} of {Format.Bytes(s.BytesTotal)}");
        else if (s.ItemsTotal > 0) sb.Append($", {s.ItemsDone.ToString(CultureInfo.InvariantCulture)} of {Format.Count(s.ItemsTotal, "item")}");
        if (s.Rate > 0) sb.Append(", ").Append(Format.Rate(s.Rate));
        if (Remaining(s, elapsed) is { } left) sb.Append(", ").Append(left).Append(" left");
        return sb.ToString();
    }

    /// <summary>Whole seconds, so the figure doesn't flicker between frames.</summary>
    private static string Elapsed(TimeSpan t) =>
        t.TotalMinutes < 1 ? ((int)t.TotalSeconds).ToString(CultureInfo.InvariantCulture) + " s" : Format.Duration(t);

    /// <summary>Time left at the average rate so far; withheld for the first seconds, when it jumps around.</summary>
    private static string? Remaining(OperationState s, TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.FromSeconds(3) || s.Fraction <= 0.01 || s.Fraction >= 1) return null;
        double seconds = elapsed.TotalSeconds * (1 - s.Fraction) / s.Fraction;
        return seconds < TimeSpan.FromDays(99).TotalSeconds ? Services.Levels.About(TimeSpan.FromSeconds(seconds)) : null;
    }

    /// <summary>A bar with eighth-block resolution where the font has the glyphs.</summary>
    internal static string Bar(double fraction, int width)
    {
        var g = Theme.G;
        fraction = Math.Clamp(double.IsFinite(fraction) ? fraction : 0, 0, 1);
        double cells = fraction * width;
        int full = (int)cells;
        string partial = "";
        if (full < width && g.BarPartials.Length > 0)
        {
            int eighths = (int)((cells - full) * 8);
            if (eighths > 0) partial = g.BarPartials[Math.Min(eighths, g.BarPartials.Length) - 1];
        }
        int empty = width - full - (partial.Length > 0 ? 1 : 0);
        return Theme.Accented(new string(g.BarFull, full) + partial) + Theme.Dim(new string(g.BarEmpty, Math.Max(0, empty)));
    }
}
