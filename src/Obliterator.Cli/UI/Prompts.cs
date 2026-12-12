using Obliterator.Cli.Terminal;

namespace Obliterator.Cli.UI;

internal static class Prompts
{
    /// <summary>
    /// A yes/no question answered with y or n; Enter takes the default, which is No unless stated, and Esc is No.
    /// The answer stays on screen afterwards so the scrollback shows what was agreed to.
    /// </summary>
    public static bool Confirm(Ui ui, string question, bool defaultYes = false, IReadOnlyList<string>? context = null)
    {
        string choices = defaultYes ? "Y/n" : "y/N";
        string asked = "  " + Theme.Accented("?") + " " + Theme.Bold(question);
        while (true)
        {
            var lines = new List<string>();
            if (context is not null) lines.AddRange(context);
            lines.Add(asked + "  " + Theme.Dim(choices) + " ");
            ui.Draw(lines, (lines.Count - 1, Text.Width(lines[^1])));
            var key = ui.Read(Ui.Tick * 10);
            if (!key.IsKey) continue;
            bool? answer = key.IsChar('y') || key.IsChar('Y') ? true
                : key.IsChar('n') || key.IsChar('N') || key.IsEscape ? false
                : key.IsEnter ? defaultYes
                : null;
            if (answer is null) continue;
            var done = new List<string>();
            if (context is not null) done.AddRange(context);
            done.Add(asked + "  " + (answer.Value ? Theme.Good("Yes") : Theme.Dim("No")));
            ui.Print(done);
            return answer.Value;
        }
    }

    /// <summary>Waits for any key.</summary>
    public static void Pause(Ui ui, string message = "Press any key to continue")
    {
        ui.Draw(["", Ui.Keys(message)]);
        while (!ui.Read(Ui.Tick * 10).IsKey) ui.Draw(["", Ui.Keys(message)]);
        ui.Clear();
    }
}
