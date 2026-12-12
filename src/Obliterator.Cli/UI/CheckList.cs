using Obliterator.Cli.Terminal;

namespace Obliterator.Cli.UI;

/// <summary>
/// A list to tick several items in: space toggles, a toggles all, Enter accepts and Esc cancels. Long lists
/// scroll like <see cref="Menu{T}"/>.
/// </summary>
internal sealed class CheckList<T>
{
    public IReadOnlyList<string> Header { get; init; } = [];
    public required IReadOnlyList<(string Label, string? Hint, T Value)> Items { get; init; }
    public ISet<int> Checked { get; init; } = new HashSet<int>();
    /// <summary>A summary of the ticked items (count, size) shown under the list.</summary>
    public Func<IReadOnlyList<T>, string>? Summary { get; init; }
    public string AcceptHint { get; init; } = "enter done";
    public int Selected { get; set; }

    /// <summary>The ticked values in list order, or null if the user cancelled.</summary>
    public List<T>? Run(Ui ui)
    {
        if (Items.Count == 0) return [];
        Selected = Math.Clamp(Selected, 0, Items.Count - 1);
        while (true)
        {
            ui.Draw(Lines(ui));
            var key = ui.Read(Ui.Tick * 10);
            if (!key.IsKey) continue;
            if (key.IsUp || key.IsChar('k')) Selected = Math.Max(0, Selected - 1);
            else if (key.IsDown || key.IsChar('j')) Selected = Math.Min(Items.Count - 1, Selected + 1);
            else if (key.Is(ConsoleKey.Home) || key.IsChar('g')) Selected = 0;
            else if (key.Is(ConsoleKey.End) || key.IsChar('G')) Selected = Items.Count - 1;
            else if (key.Is(ConsoleKey.PageUp)) Selected = Math.Max(0, Selected - Page(ui));
            else if (key.Is(ConsoleKey.PageDown)) Selected = Math.Min(Items.Count - 1, Selected + Page(ui));
            else if (key.IsChar(' ') || key.Is(ConsoleKey.Insert))
            {
                if (!Checked.Remove(Selected)) Checked.Add(Selected);
                if (key.Is(ConsoleKey.Insert)) Selected = Math.Min(Items.Count - 1, Selected + 1);
            }
            else if (key.IsChar('a') || key.IsCtrl(ConsoleKey.A))
            {
                // All ticked: clear; otherwise tick everything.
                if (Checked.Count == Items.Count) Checked.Clear();
                else for (int i = 0; i < Items.Count; i++) Checked.Add(i);
            }
            else if (key.IsEnter) return Values();
            else if (key.IsEscape || key.IsChar('q')) return null;
        }
    }

    private List<T> Values() => Enumerable.Range(0, Items.Count).Where(Checked.Contains).Select(i => Items[i].Value).ToList();

    private int Page(Ui ui) => Math.Max(1, ui.Room(Header.Count + 5) - 1);

    internal List<string> Lines(Ui ui)
    {
        var g = Theme.G;
        var lines = new List<string>(Header);
        if (Header.Count > 0) lines.Add("");
        int room = ui.Room(lines.Count + 4);
        int first = 0, count = Items.Count;
        if (count > room)
        {
            count = Math.Max(1, room - 2);
            first = Math.Clamp(Selected - count / 2, 0, Items.Count - count);
        }
        if (first > 0) lines.Add("    " + Theme.Dim($"{g.Up} {first} more"));
        int labelWidth = Math.Min(Items.Skip(first).Take(count).Max(i => Text.Width(i.Label)), Math.Max(10, ui.Width / 2));
        for (int i = first; i < first + count; i++)
        {
            var (label, hint, _) = Items[i];
            bool selected = i == Selected, ticked = Checked.Contains(i);
            string pointer = selected ? Theme.Accented(g.Pointer) : new string(' ', Text.Width(g.Pointer));
            string box = ticked ? Theme.Accented(g.Marked) : Theme.Dim(g.Unmarked);
            string text = Text.Fit(label, labelWidth);
            if (selected) text = Theme.Bold(text);
            lines.Add($"  {pointer} {box} {text}{(string.IsNullOrEmpty(hint) ? "" : "  " + Theme.Dim(hint))}");
        }
        int after = Items.Count - first - count;
        if (after > 0) lines.Add("    " + Theme.Dim($"{g.Down} {after} more"));
        lines.Add("");
        string summary = Summary?.Invoke(Values()) ?? $"{Checked.Count} of {Items.Count} selected";
        lines.Add("  " + summary);
        lines.Add(Ui.Keys("space select", "a all", AcceptHint, "esc cancel"));
        return lines;
    }
}
