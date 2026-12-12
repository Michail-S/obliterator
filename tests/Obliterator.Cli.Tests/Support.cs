using System.Runtime.CompilerServices;
using System.Text;
using Obliterator.Cli;
using Obliterator.Cli.Commands;
using Obliterator.Cli.Terminal;
using Obliterator.Core.Settings;
using Obliterator.Core.Trash;

namespace Obliterator.Cli.Tests;

internal static class TestSetup
{
    /// <summary>One theme for the whole run (it is static): Unicode symbols, no colour, so output can be compared as text.</summary>
    [ModuleInitializer]
    internal static void Init() => Theme.Configure(Caps(interactive: true));

    public static TerminalCaps Caps(bool interactive) =>
        new(interactive, interactive, false, ColorLevel.None, false, interactive, Glyphs.Rich);
}

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "obliterator-cli-test-" + Guid.NewGuid().ToString("N"));

    public TempDir() => Directory.CreateDirectory(Path);

    /// <summary>Full paths with the platform's separator, as the command line itself produces them.</summary>
    public string Sub(string name)
    {
        string p = System.IO.Path.GetFullPath(System.IO.Path.Combine(Path, name));
        Directory.CreateDirectory(p);
        return p;
    }

    public string File(string name, string content = "data")
    {
        string p = System.IO.Path.GetFullPath(System.IO.Path.Combine(Path, name));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p)!);
        System.IO.File.WriteAllText(p, content);
        return p;
    }

    public void Dispose()
    {
        try { Directory.Delete(Path, true); } catch { }
    }
}

/// <summary>
/// A character-cell screen that replays the escape sequences the command line writes (cursor up/down, column,
/// erase line, erase down), so tests can check what a person would actually see, including redraws.
/// </summary>
internal sealed class VirtualScreen(int width, int height)
{
    private readonly List<List<string>> _rows = [new()];
    private int _row, _col;

    public int Width { get; set; } = width;
    public int Height { get; set; } = height;
    /// <summary>Set when a cursor-up tried to go above the visible screen (a redraw bug).</summary>
    public bool MovedAboveScreen { get; private set; }
    /// <summary>Set when text ran past the right edge and wrapped.</summary>
    public bool Wrapped { get; private set; }

    private int Top => Math.Max(0, _rows.Count - Height);

    public void Write(string s)
    {
        int i = 0;
        while (i < s.Length)
        {
            char c = s[i];
            if (c == '\x1b' && i + 1 < s.Length && s[i + 1] == '[')
            {
                int j = i + 2;
                while (j < s.Length && (s[j] is >= '0' and <= '9' or ';' or '?')) j++;
                if (j >= s.Length) return;
                string args = s[(i + 2)..j];
                Csi(s[j], args);
                i = j + 1;
                continue;
            }
            if (c == '\x1b' && i + 1 < s.Length && s[i + 1] == ']')
            {
                int end = s.IndexOf('\a', i);
                i = end < 0 ? s.Length : end + 1;
                continue;
            }
            if (c == '\r') { _col = 0; i++; continue; }
            if (c == '\n') { NewLine(); i++; continue; }
            var rune = Rune.GetRuneAt(s, i);
            i += rune.Utf16SequenceLength;
            Put(rune);
        }
    }

    private void Csi(char final, string args)
    {
        int n = int.TryParse(args.TrimStart('?').Split(';')[0], out int v) ? v : 0;
        switch (final)
        {
            case 'A':
                int target = _row - Math.Max(1, n);
                if (target < Top) { MovedAboveScreen = true; target = Top; }
                _row = target;
                break;
            case 'B':
                _row = Math.Min(_rows.Count - 1, _row + Math.Max(1, n));
                break;
            case 'G':
                _col = Math.Max(0, n - 1);
                break;
            case 'K':
                if (_col < _rows[_row].Count) _rows[_row].RemoveRange(_col, _rows[_row].Count - _col);
                break;
            case 'J':
                if (_col < _rows[_row].Count) _rows[_row].RemoveRange(_col, _rows[_row].Count - _col);
                for (int r = _row + 1; r < _rows.Count; r++) _rows[r].Clear();
                break;
        }
    }

    private void NewLine()
    {
        // A terminal turns "\n" into a carriage return and a line feed.
        _row++;
        _col = 0;
        if (_row == _rows.Count) _rows.Add([]);
    }

    private void Put(Rune rune)
    {
        int w = Terminal.Text.Width(rune);
        if (w == 0) return;
        if (_col + w > Width)
        {
            Wrapped = true;
            NewLine();
        }
        var row = _rows[_row];
        while (row.Count < _col + w) row.Add(" ");
        row[_col] = rune.ToString();
        if (w == 2) row[_col + 1] = "";
        _col += w;
    }

    /// <summary>Every line written, scrollback included, without trailing blank lines.</summary>
    public List<string> Lines()
    {
        var lines = _rows.Select(r => string.Concat(r).TrimEnd()).ToList();
        while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        return lines;
    }

    public string Text => string.Join("\n", Lines());

    /// <summary>The rows currently in the window.</summary>
    public List<string> Visible() => _rows.Skip(Top).Select(r => string.Concat(r).TrimEnd()).ToList();
}

/// <summary>Feeds written text to a <see cref="VirtualScreen"/>.</summary>
internal sealed class ScreenWriter(VirtualScreen screen) : TextWriter
{
    public override Encoding Encoding => Encoding.UTF8;
    public override void Write(char value) => screen.Write(value.ToString());
    public override void Write(string? value) { if (value is not null) screen.Write(value); }
    public override void WriteLine(string? value) => Write(value + "\n");
    public override void WriteLine() => Write("\n");
}

/// <summary>
/// A terminal whose keyboard is a script. When the script runs out, input reads as closed, so a test that
/// expects more keys than it gave ends instead of hanging. While <see cref="Busy"/> says an operation runs,
/// the script pauses (as a person waits for progress to finish) unless the next key was queued for it.
/// </summary>
internal sealed class ScriptedTerminal : ITerminal
{
    private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(30);
    private readonly Queue<(KeyPress Key, bool DuringOperation)> _keys = new();
    private readonly System.Diagnostics.Stopwatch _stalled = System.Diagnostics.Stopwatch.StartNew();
    private readonly StringWriter _out = new(), _err = new();
    private readonly bool _interactive;

    public ScriptedTerminal(bool interactive, int width = 100, int height = 40)
    {
        _interactive = interactive;
        Caps = TestSetup.Caps(interactive);
        Screen = new VirtualScreen(width, height);
        ScreenOut = new ScreenWriter(Screen);
    }

    public VirtualScreen Screen { get; }
    private ScreenWriter ScreenOut { get; }
    public TerminalCaps Caps { get; }
    public int Width { get => Screen.Width; set => Screen.Width = value; }
    public int Height { get => Screen.Height; set => Screen.Height = value; }
    public TextWriter Out => _interactive ? ScreenOut : _out;
    public TextWriter Err => _err;
    public TextWriter? Ui => _interactive ? ScreenOut : null;
    public bool CursorVisible { get; private set; } = true;

    public string OutText => _interactive ? Screen.Text : _out.ToString();
    public string ErrText => _err.ToString();

    public void ClearOutput()
    {
        _out.GetStringBuilder().Clear();
        _err.GetStringBuilder().Clear();
    }

    /// <summary>True while an operation runs (wired to <see cref="Signals"/>).</summary>
    public Func<bool> Busy { get; set; } = () => false;

    public ScriptedTerminal Type(string text)
    {
        foreach (char c in text) _keys.Enqueue((KeyPress.Of(c), false));
        return this;
    }

    public ScriptedTerminal Press(params ConsoleKey[] keys)
    {
        foreach (var k in keys) _keys.Enqueue((KeyPress.Of(k), false));
        return this;
    }

    public ScriptedTerminal Ctrl(ConsoleKey key)
    {
        _keys.Enqueue((KeyPress.Of(key, '\0', ConsoleModifiers.Control), false));
        return this;
    }

    public ScriptedTerminal Enqueue(KeyPress key)
    {
        _keys.Enqueue((key, false));
        return this;
    }

    /// <summary>A key for a running operation to read (Esc to stop it); waits until one runs.</summary>
    public ScriptedTerminal DuringOperation(KeyPress key)
    {
        _keys.Enqueue((key, true));
        return this;
    }

    public int Remaining => _keys.Count;

    public KeyPress ReadKey(TimeSpan timeout)
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (_keys.Count > 0 && _keys.Peek().DuringOperation != Busy())
        {
            // A test waiting for something that never comes: give up rather than hang.
            if (_stalled.Elapsed > MaxWait) { _keys.Clear(); return KeyPress.Closed; }
            if (timeout <= TimeSpan.Zero || waited.Elapsed >= timeout) return KeyPress.TimedOut;
            Thread.Sleep(5);
        }
        _stalled.Restart();
        return _keys.Count > 0 ? _keys.Dequeue().Key : KeyPress.Closed;
    }

    public void SetCursorVisible(bool visible) => CursorVisible = visible;
}

/// <summary>A command-line context on a scripted terminal, with its own settings folder and trash.</summary>
internal sealed class TestEnv : IDisposable
{
    public TestEnv(bool interactive = false, int width = 100, int height = 40)
    {
        Dir = new TempDir();
        ConfigDir = Dir.Sub("config");
        TrashRoot = Dir.Sub("Trash");
        Term = new ScriptedTerminal(interactive, width, height);
        Signals = new Signals();
        Term.Busy = () => Signals.Busy;
        Ctx = new CliContext(Term, Signals, () => new SettingsStore(ConfigDir), () => new FreedesktopTrash([TrashRoot]));
    }

    public TempDir Dir { get; }
    public string ConfigDir { get; }
    public string TrashRoot { get; }
    public ScriptedTerminal Term { get; }
    public Signals Signals { get; }
    public CliContext Ctx { get; }

    public SettingsStore FreshStore() => new(ConfigDir);

    public int Run(params string[] args)
    {
        var list = args.ToList();
        var globals = CommandLine.ExtractGlobals(list);
        return Program.Dispatch(Ctx, list, globals);
    }

    /// <summary>Puts a file in the test trash as if deleted <paramref name="age"/> ago.</summary>
    public string Trash(string name, TimeSpan age, string content = "trashed")
    {
        string data = Path.Combine(TrashRoot, "files", name);
        Directory.CreateDirectory(Path.GetDirectoryName(data)!);
        File.WriteAllText(data, content);
        Directory.CreateDirectory(Path.Combine(TrashRoot, "info"));
        string when = (DateTime.Now - age).ToString("yyyy-MM-ddTHH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        File.WriteAllText(Path.Combine(TrashRoot, "info", name + ".trashinfo"), $"[Trash Info]\nPath=/home/test/{name}\nDeletionDate={when}\n");
        return data;
    }

    public void Dispose()
    {
        Signals.Dispose();
        Dir.Dispose();
    }
}
