using System.Globalization;

namespace Obliterator.Cli.Terminal;

/// <summary>The real console.</summary>
internal sealed class SystemTerminal : ITerminal, IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(15);

    private readonly Signals _signals;
    private readonly WinConsole.State? _windows;
    private readonly SafeWriter _out;
    private readonly SafeWriter _err;
    private int _lastWidth, _lastHeight;
    private bool _cursorHidden;
    private int _restored;

    public TerminalCaps Caps { get; }
    public TextWriter Out => _out;
    public TextWriter Err => _err;
    public TextWriter? Ui { get; }

    public SystemTerminal(ColorChoice colors, bool ascii, Signals signals)
    {
        _signals = signals;
        bool stdin = !Console.IsInputRedirected, stdout = !Console.IsOutputRedirected, stderr = !Console.IsErrorRedirected;
        bool vt = false;
        if (OperatingSystem.IsWindows())
        {
            _windows = WinConsole.Setup(stdout, stderr);
            vt = _windows.VirtualTerminal;
        }
        Caps = TerminalCaps.Detect(
            new TerminalFacts(OperatingSystem.IsWindows(), stdin, stdout, stderr, vt, Environment.GetEnvironmentVariable),
            colors, ascii);
        _out = new SafeWriter(Console.OpenStandardOutput());
        _err = new SafeWriter(Console.OpenStandardError());
        Ui = !Caps.CursorControl ? null : stdout ? _out : stderr ? _err : null;
        (_lastWidth, _lastHeight) = (Width, Height);
    }

    public int Width => ReadSize(() => Console.WindowWidth, "COLUMNS", 80);
    public int Height => ReadSize(() => Console.WindowHeight, "LINES", 24);

    private static int ReadSize(Func<int> read, string variable, int fallback)
    {
        try
        {
            int value = read();
            if (value > 0) return value;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or PlatformNotSupportedException) { }
        return int.TryParse(Environment.GetEnvironmentVariable(variable), NumberStyles.None, CultureInfo.InvariantCulture, out int env) && env > 0
            ? env : fallback;
    }

    public KeyPress ReadKey(TimeSpan timeout)
    {
        Ui?.Flush();
        long deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        while (true)
        {
            if (_signals.TakeInterrupt()) return KeyPress.Interrupted;
            int w = Width, h = Height;
            if (w != _lastWidth || h != _lastHeight)
            {
                (_lastWidth, _lastHeight) = (w, h);
                return KeyPress.Resized;
            }
            try
            {
                if (Console.KeyAvailable) return KeyPress.Of(Console.ReadKey(intercept: true));
            }
            catch (InvalidOperationException) { return KeyPress.Closed; } // input redirected or closed
            catch (IOException) { return KeyPress.Closed; }
            if (Environment.TickCount64 >= deadline) return KeyPress.TimedOut;
            Thread.Sleep(PollInterval);
        }
    }

    public void SetCursorVisible(bool visible)
    {
        if (Ui is null || _cursorHidden == !visible) return;
        _cursorHidden = !visible;
        Ui.Write(visible ? Ansi.ShowCursor : Ansi.HideCursor);
        Ui.Flush();
    }

    /// <summary>Puts the console back as it was: cursor, colours, code page. Safe to call more than once and from any thread.</summary>
    public void Restore()
    {
        if (Interlocked.Exchange(ref _restored, 1) == 1) return;
        if (Ui is not null && Caps.CursorControl)
        {
            Ui.Write(Ansi.Reset + Ansi.ShowCursor);
            _cursorHidden = false;
        }
        _out.Flush();
        _err.Flush();
        if (OperatingSystem.IsWindows() && _windows is not null) WinConsole.Restore(_windows);
    }

    public void Dispose() => Restore();
}
