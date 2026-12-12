using System.Runtime.InteropServices;

namespace Obliterator.Cli.Terminal;

/// <summary>
/// Turns Ctrl+C and termination signals into orderly stops. While an operation runs, the first Ctrl+C cancels
/// it between writes (a shred leaves the rest in place, a free-space wipe deletes its fill files) and a second
/// one quits at once. SIGTERM and SIGHUP (service stop, closed terminal or SSH session) always stop gracefully.
/// Outside an operation Ctrl+C is queued as an input event, so menus and prompts can unwind and restore the
/// terminal instead of the process dying mid-frame.
/// </summary>
internal sealed class Signals : IDisposable
{
    private readonly List<PosixSignalRegistration> _registrations = new();
    private readonly Lock _gate = new();
    private readonly ManualResetEventSlim _idle = new(initialState: true);
    private CancellationTokenSource? _operation;
    private int _pendingInterrupts;

    /// <summary>Called on a second Ctrl+C during an operation; restores the terminal and exits.</summary>
    public Action? ForceQuit { get; set; }

    /// <summary>A termination signal (SIGTERM, SIGHUP) arrived: finish up and exit.</summary>
    public bool Terminating { get; private set; }

    public static Signals Install()
    {
        var signals = new Signals();
        foreach (var signal in new[] { PosixSignal.SIGINT, PosixSignal.SIGQUIT, PosixSignal.SIGTERM, PosixSignal.SIGHUP })
        {
            try { signals._registrations.Add(PosixSignalRegistration.Create(signal, signals.Handle)); }
            catch (PlatformNotSupportedException) { }
        }
        return signals;
    }

    /// <summary>Starts an operation that the next Ctrl+C or termination signal cancels.</summary>
    public CancellationToken BeginOperation()
    {
        lock (_gate)
        {
            _operation?.Dispose();
            _operation = new CancellationTokenSource();
            if (Terminating) _operation.Cancel();
            _idle.Reset();
            return _operation.Token;
        }
    }

    public void EndOperation()
    {
        lock (_gate)
        {
            _operation?.Dispose();
            _operation = null;
            _idle.Set();
        }
    }

    /// <summary>An operation is running.</summary>
    internal bool Busy => !_idle.IsSet;

    /// <summary>True (once) if Ctrl+C was pressed outside an operation since the last call.</summary>
    public bool TakeInterrupt() => Interlocked.Exchange(ref _pendingInterrupts, 0) > 0 || Terminating;

    /// <summary>Raises an interrupt as if Ctrl+C had been pressed (tests).</summary>
    internal void Raise() => Interlocked.Increment(ref _pendingInterrupts);

    private void Handle(PosixSignalContext context)
    {
        context.Cancel = true;
        bool terminate = context.Signal is PosixSignal.SIGTERM or PosixSignal.SIGHUP;
        bool force = false;
        lock (_gate)
        {
            if (terminate)
            {
                Terminating = true;
                _operation?.Cancel();
                Interlocked.Increment(ref _pendingInterrupts);
            }
            else if (_operation is { } operation)
            {
                if (operation.IsCancellationRequested) force = true;
                else operation.Cancel();
            }
            else Interlocked.Increment(ref _pendingInterrupts);
        }

        if (force) ForceQuit?.Invoke();
        // Windows ends the process a few seconds after a console close or logoff, whatever the handler does.
        // Hold the handler until the operation has cleaned up, so a free-space wipe doesn't leave the drive full.
        else if (terminate && OperatingSystem.IsWindows()) _idle.Wait(TimeSpan.FromSeconds(4.5));
    }

    public void Dispose()
    {
        foreach (var r in _registrations) r.Dispose();
        _registrations.Clear();
    }
}
