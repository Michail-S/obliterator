using System.Globalization;
using Obliterator.Cli.Terminal;

namespace Obliterator.Cli.UI;

internal sealed class MenuItem<T>(string label, T value, string? hint = null, bool enabled = true)
{
    public string Label { get; } = label;
    public T Value { get; } = value;
    public string? Hint { get; } = hint;
    public bool Enabled { get; } = enabled;
    /// <summary>Paints the label (e.g. red for the destructive choice); applied only when the item isn't disabled.</summary>
    public Func<string, string>? Style { get; init; }
}

/// <summary>What a custom key handler wants the menu to do.</summary>
internal enum MenuKeyResult { NotHandled, Redraw, Choose, Back }

/// <summary>
/// A vertical list to pick one item from: arrows (or j/k) move, Enter or → picks, Esc / ← / q goes back, and
/// 1–9 pick directly. Long lists scroll; disabled items are skipped.
/// </summary>
internal sealed class Menu<T>
{
    public IReadOnlyList<string> Header { get; init; } = [];
    public required IReadOnlyList<MenuItem<T>> Items { get; init; }
    public int Selected { get; set; }
    /// <summary>Extra lines under the list about the highlighted item.</summary>
    public Func<MenuItem<T>, IReadOnlyList<string>>? Details { get; init; }
    public string BackHint { get; init; } = "esc back";
    public bool AllowBack { get; init; } = true;
    public bool Numbers { get; init; } = true;
    /// <summary>Handles keys the menu doesn't (e.g. space to toggle); gets the highlighted item.</summary>
    public Func<KeyPress, MenuItem<T>, MenuKeyResult>? OnKey { get; init; }
    /// <summary>Extra key hints shown before the standard ones.</summary>
    public IReadOnlyList<string> ExtraHints { get; init; } = [];

    /// <summary>Returns the chosen item, or null when the user went back.</summary>
    public MenuItem<T>? Run(Ui ui)
    {
        if (Items.Count == 0) throw new InvalidOperationException("A menu needs at least one item.");
        Selected = Math.Clamp(Selected, 0, Items.Count - 1);
        if (!Items[Selected].Enabled) Selected = Step(Selected, +1);
        while (true)
        {
            ui.Draw(Lines(ui));
            var key = ui.Read(Ui.Tick * 10);
            if (!key.IsKey) continue; // timeout or resize: redraw
            var current = Items[Selected];
            if (OnKey?.Invoke(key, current) is { } custom && custom != MenuKeyResult.NotHandled)
            {
                if (custom == MenuKeyResult.Choose && current.Enabled) return current;
                if (custom == MenuKeyResult.Back && AllowBack) return null;
                continue;
            }
            if (key.IsUp || key.IsChar('k')) Selected = Step(Selected, -1);
            else if (key.IsDown || key.IsChar('j') || key.Is(ConsoleKey.Tab)) Selected = Step(Selected, +1);
            else if (key.Is(ConsoleKey.Home) || key.IsChar('g')) Selected = Step(-1, +1);
            else if (key.Is(ConsoleKey.End) || key.IsChar('G')) Selected = Step(Items.Count, -1);
            else if (key.Is(ConsoleKey.PageUp)) Selected = Jump(-Page(ui));
            else if (key.Is(ConsoleKey.PageDown)) Selected = Jump(+Page(ui));
            else if (key.IsEnter || key.Is(ConsoleKey.RightArrow) || key.IsChar('l'))
            {
                if (current.Enabled) return current;
            }
            else if (AllowBack && (key.IsEscape || key.Is(ConsoleKey.LeftArrow) || key.IsChar('h') || key.IsChar('q') || key.IsBackspace))
                return null;
            else if (Numbered && key.IsText && key.Char is >= '1' and <= '9')
            {
                int index = key.Char - '1';
                if (index < Items.Count && Items[index].Enabled) { Selected = index; ui.Draw(Lines(ui)); return Items[index]; }
            }
        }
    }

    private const int MinListRows = 5;

    /// <summary>Numbers are shown, and typed, only while every item has a single digit.</summary>
    private bool Numbered => Numbers && Items.Count <= 9;

    private int Page(Ui ui) => Math.Max(1, ui.Room(Header.Count + 4) - 1);

    private int Step(int from, int direction)
    {
        for (int i = from + direction; i >= 0 && i < Items.Count; i += direction)
            if (Items[i].Enabled) return i;
        return Math.Clamp(from, 0, Items.Count - 1) is var clamped && Items[clamped].Enabled ? clamped : Selected;
    }

    private int Jump(int delta)
    {
        int target = Math.Clamp(Selected + delta, 0, Items.Count - 1);
        if (Items[target].Enabled) return target;
        int next = Step(target, Math.Sign(delta));
        return Items[next].Enabled ? next : Step(target, -Math.Sign(delta));
    }

    internal List<string> Lines(Ui ui)
    {
        var g = Theme.G;
        var lines = new List<string>(Header);
        if (Header.Count > 0) lines.Add("");

        var details = Details?.Invoke(Items[Selected]) ?? [];
        var hints = new List<string>(ExtraHints) { g.Up + g.Down + " move", "enter select" };
        if (AllowBack) hints.Add(BackHint);

        // The list, its "more" markers and the details share what the header and key hints leave. Details give
        // way first: the list, and the selection in it, must stay on screen in a small window.
        int available = ui.Height - 1 - lines.Count - 2;
        int listNeed = Math.Min(Items.Count, MinListRows) + (Items.Count > MinListRows ? 2 : 0);
        int detailRoom = available - listNeed - 1;
        if (details.Count > detailRoom)
            details = detailRoom >= 2 ? [.. details.Take(detailRoom - 1), "    " + Theme.Dim(g.Ellipsis)] : [];
        int room = Math.Max(3, available - (details.Count > 0 ? details.Count + 1 : 0));

        int first = 0, count = Items.Count;
        if (count > room)
        {
            count = Math.Max(1, room - 2); // leave space for the "more" markers
            first = Math.Clamp(Selected - count / 2, 0, Items.Count - count);
        }
        if (first > 0) lines.Add("    " + Theme.Dim($"{g.Up} {first} more"));

        bool numbered = Numbered;
        int labelWidth = Items.Max(i => Text.Width(i.Label));
        for (int i = first; i < first + count; i++)
        {
            var item = Items[i];
            bool selected = i == Selected;
            string pointer = selected ? Theme.Accented(g.Pointer) : new string(' ', Text.Width(g.Pointer));
            string number = numbered ? Theme.Dim((i + 1).ToString(CultureInfo.InvariantCulture) + ".") + " " : "";
            string label = Text.PadRight(item.Label, labelWidth);
            if (!item.Enabled) label = Theme.Dim(label);
            else if (item.Style is not null) label = item.Style(label);
            else if (selected) label = Theme.Bold(Theme.Accented(label));
            string hint = string.IsNullOrEmpty(item.Hint) ? "" : "  " + Theme.Dim(item.Hint);
            lines.Add($"  {pointer} {number}{label}{hint}");
        }
        int after = Items.Count - first - count;
        if (after > 0) lines.Add("    " + Theme.Dim($"{g.Down} {after} more"));

        if (details.Count > 0)
        {
            lines.Add("");
            lines.AddRange(details);
        }
        lines.Add("");
        lines.Add(Ui.Keys(hints.ToArray()));
        return lines;
    }
}
