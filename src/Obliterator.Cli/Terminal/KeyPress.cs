namespace Obliterator.Cli.Terminal;

internal enum KeyEvent
{
    /// <summary>A key was pressed.</summary>
    Key,
    /// <summary>Nothing happened before the timeout.</summary>
    Timeout,
    /// <summary>The window changed size; redraw.</summary>
    Resize,
    /// <summary>Ctrl+C, or the process was asked to stop.</summary>
    Interrupt,
    /// <summary>Standard input closed.</summary>
    EndOfInput,
}

/// <summary>One input event. Keys keep the console's own key, character and modifiers.</summary>
internal readonly record struct KeyPress(KeyEvent Event, ConsoleKey Key = 0, char Char = '\0', ConsoleModifiers Modifiers = 0)
{
    public static readonly KeyPress TimedOut = new(KeyEvent.Timeout);
    public static readonly KeyPress Resized = new(KeyEvent.Resize);
    public static readonly KeyPress Interrupted = new(KeyEvent.Interrupt);
    public static readonly KeyPress Closed = new(KeyEvent.EndOfInput);

    public static KeyPress Of(ConsoleKeyInfo k) => new(KeyEvent.Key, k.Key, k.KeyChar, k.Modifiers);
    public static KeyPress Of(ConsoleKey key, char c = '\0', ConsoleModifiers modifiers = 0) => new(KeyEvent.Key, key, c, modifiers);
    public static KeyPress Of(char c) => new(KeyEvent.Key, CharToKey(c), c);

    public bool IsKey => Event == KeyEvent.Key;
    public bool Ctrl => (Modifiers & ConsoleModifiers.Control) != 0;
    public bool Alt => (Modifiers & ConsoleModifiers.Alt) != 0;

    /// <summary>
    /// A printable character. AltGr combinations (how '@', '\' or '{' are typed on many keyboards) arrive with
    /// Ctrl and Alt both set, so only Ctrl without Alt disqualifies a character.
    /// </summary>
    public bool IsText => IsKey && Char >= ' ' && Char != '\x7f' && !char.IsControl(Char) && !(Ctrl && !Alt);

    public bool IsChar(char c) => IsText && Char == c;

    /// <summary>The key with no Ctrl or Alt held.</summary>
    public bool Is(ConsoleKey key) => IsKey && Key == key && !Ctrl && !Alt;

    public bool IsCtrl(ConsoleKey key) => IsKey && Key == key && Ctrl && !Alt;

    public bool IsEnter => IsKey && (Key == ConsoleKey.Enter || Char is '\r' or '\n') && !Alt;
    public bool IsEscape => IsKey && Key == ConsoleKey.Escape;
    public bool IsBackspace => IsKey && (Key == ConsoleKey.Backspace || Char is '\b' or '\x7f') && !Ctrl;
    public bool IsUp => Is(ConsoleKey.UpArrow) || IsCtrl(ConsoleKey.P);
    public bool IsDown => Is(ConsoleKey.DownArrow) || IsCtrl(ConsoleKey.N);

    private static ConsoleKey CharToKey(char c) => c switch
    {
        >= 'a' and <= 'z' => ConsoleKey.A + (c - 'a'),
        >= 'A' and <= 'Z' => ConsoleKey.A + (c - 'A'),
        >= '0' and <= '9' => ConsoleKey.D0 + (c - '0'),
        ' ' => ConsoleKey.Spacebar,
        '\r' or '\n' => ConsoleKey.Enter,
        '\t' => ConsoleKey.Tab,
        _ => 0,
    };
}
