using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Obliterator.Cli.Terminal;

/// <summary>
/// Windows console set-up: virtual terminal processing (so escape sequences draw instead of printing) and the
/// UTF-8 output code page. Both are console-wide and outlive the process, so the originals are put back on exit.
/// </summary>
[SupportedOSPlatform("windows")]
internal static unsafe partial class WinConsole
{
    private const int StdOutputHandle = -11;
    private const int StdErrorHandle = -12;
    private const uint EnableProcessedOutput = 0x0001;
    private const uint EnableVirtualTerminalProcessing = 0x0004;
    private const uint Utf8CodePage = 65001;

    [LibraryImport("kernel32.dll")]
    private static partial nint GetStdHandle(int handle);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetConsoleMode(nint handle, out uint mode);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetConsoleMode(nint handle, uint mode);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetConsoleOutputCP();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetConsoleOutputCP(uint codePage);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetConsoleProcessList(uint* processes, uint count);

    /// <summary>What <see cref="Setup"/> changed, put back by <see cref="Restore"/>.</summary>
    public sealed class State
    {
        internal readonly List<(nint Handle, uint Mode)> Modes = new();
        internal uint? CodePage;
        public bool VirtualTerminal { get; internal set; }
    }

    public static State Setup(bool stdoutIsConsole, bool stderrIsConsole)
    {
        var state = new State();
        bool any = false, vt = true;
        foreach (var (isConsole, id) in new[] { (stdoutIsConsole, StdOutputHandle), (stderrIsConsole, StdErrorHandle) })
        {
            if (!isConsole) continue;
            any = true;
            nint handle = GetStdHandle(id);
            if (handle is 0 or -1 || !GetConsoleMode(handle, out uint mode)) { vt = false; continue; }
            if ((mode & EnableVirtualTerminalProcessing) != 0) continue;
            if (SetConsoleMode(handle, mode | EnableProcessedOutput | EnableVirtualTerminalProcessing)) state.Modes.Add((handle, mode));
            else vt = false; // a console host older than Windows 10
        }
        state.VirtualTerminal = any && vt;
        if (any)
        {
            uint codePage = GetConsoleOutputCP();
            if (codePage != Utf8CodePage && SetConsoleOutputCP(Utf8CodePage)) state.CodePage = codePage;
        }
        return state;
    }

    public static void Restore(State state)
    {
        if (state.CodePage is { } codePage) SetConsoleOutputCP(codePage);
        foreach (var (handle, mode) in state.Modes) SetConsoleMode(handle, mode);
        state.Modes.Clear();
        state.CodePage = null;
    }

    /// <summary>
    /// True when no other process shares this console: started by double-clicking, so the window closes the
    /// moment the process ends.
    /// </summary>
    public static bool OwnsConsole()
    {
        try
        {
            uint* list = stackalloc uint[4];
            return GetConsoleProcessList(list, 4) == 1;
        }
        catch { return false; }
    }
}
