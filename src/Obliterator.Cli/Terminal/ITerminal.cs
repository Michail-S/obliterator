namespace Obliterator.Cli.Terminal;

/// <summary>The process's terminal: output streams, size and keyboard. Swapped for a scripted one in tests.</summary>
internal interface ITerminal
{
    TerminalCaps Caps { get; }

    /// <summary>Columns; 80 when unknown.</summary>
    int Width { get; }

    /// <summary>Rows; 24 when unknown.</summary>
    int Height { get; }

    /// <summary>Results: what a script captures.</summary>
    TextWriter Out { get; }

    /// <summary>Errors and warnings.</summary>
    TextWriter Err { get; }

    /// <summary>
    /// Where prompts, menus and live progress are drawn: standard output when it is a terminal, otherwise
    /// standard error when that is one (so "> file" still shows progress), otherwise nowhere.
    /// </summary>
    TextWriter? Ui { get; }

    /// <summary>Questions can be asked: the keyboard can be read and there is somewhere to draw.</summary>
    bool CanPrompt => Caps.StdinIsTerminal && Ui is not null;

    /// <summary>Waits up to <paramref name="timeout"/> for a key, a resize or an interrupt.</summary>
    KeyPress ReadKey(TimeSpan timeout);

    void SetCursorVisible(bool visible);
}
