using Obliterator.Cli.Terminal;
using Obliterator.Cli.UI;

namespace Obliterator.Cli.Commands;

/// <summary>Every command, in the order the help lists them, and the help itself.</summary>
internal static class Registry
{
    public static CommandSpec HelpSpec { get; } = new()
    {
        Name = "help",
        Summary = "Show help for a command",
        Arguments = "[command]",
        MaxArgs = 3,
        Run = RunHelp,
    };

    public static IReadOnlyList<CommandSpec> All { get; } =
    [
        ShredCommand.Spec,
        TrashCommands.List,
        TrashCommands.Empty,
        DiskCommands.WipeFree,
        DiskCommands.Drives,
        InfoCommands.Levels,
        AutopilotCommands.Status,
        AutopilotCommands.Set,
        AutopilotCommands.RunCommand,
        ConfigCommands.List,
        ConfigCommands.Get,
        ConfigCommands.Set,
        ConfigCommands.PathCommand,
        DoctorCommand.Spec,
        InfoCommands.Activity,
        InfoCommands.Info,
        InfoCommands.Version,
        HelpSpec,
    ];

    private static int RunHelp(CliContext ctx, ParsedArgs args)
    {
        if (args.Positionals.Count == 0)
        {
            Shared.Print(ctx, Overview(Shared.Width(ctx)));
            return ExitCodes.Ok;
        }
        string name = string.Join(' ', args.Positionals);
        var spec = Find(name) ?? throw new UsageException(
            $"No command called '{Text.Safe(name)}'." + (CommandLine.Suggest(name, All.Select(c => c.Name)) is { } s ? $" Did you mean '{s}'?" : ""));
        Shared.Print(ctx, ForCommand(spec, Shared.Width(ctx)));
        return ExitCodes.Ok;
    }

    public static CommandSpec? Find(string name) =>
        All.FirstOrDefault(c => c.Name == name) ?? All.FirstOrDefault(c => c.Aliases.Contains(name));

    /// <summary>"trash [list]" for a command that its group's name runs on its own.</summary>
    private static string DisplayName(CommandSpec c)
    {
        string? group = c.Aliases.FirstOrDefault(a => c.Name.StartsWith(a + " ", StringComparison.Ordinal));
        string name = group is null ? c.Name : $"{group} [{c.Name[(group.Length + 1)..]}]";
        return c.Arguments.Length > 0 ? name + " " + c.Arguments : name;
    }

    public static List<string> Overview(int width)
    {
        string cmd = Product.Command;
        var lines = new List<string>
        {
            Text.Truncate(Banner.TitleLine(), width),
            "",
            Theme.Bold("Usage"),
        };
        var usage = new Table().Add("").Add("", wrap: true);
        usage.Row(cmd, Theme.Dim("open the interactive menu"));
        usage.Row(cmd + " <command> [options]", "");
        lines.AddRange(usage.Render(width, header: false));
        lines.Add("");
        lines.Add(Theme.Bold("Commands"));
        var commands = new Table().Add("").Add("", wrap: true);
        foreach (var c in All) commands.Row(Theme.Accented(DisplayName(c)), c.Summary);
        lines.AddRange(commands.Render(width, header: false));
        lines.Add("");
        lines.Add(Theme.Bold("Options"));
        lines.AddRange(OptionTable(CommandLine.Globals, width));
        lines.Add("");
        lines.AddRange(Text.Wrap($"Run '{cmd} help <command>' for a command's options and examples.", width - 1));
        lines.Add("");
        lines.Add(Theme.Bold("Exit codes"));
        var codes = new Table().Add("", right: true).Add("", wrap: true);
        codes.Row("0", "done");
        codes.Row("1", "failed");
        codes.Row("2", "usage error");
        codes.Row("3", "not confirmed (no --yes, or the answer was no)");
        codes.Row("130", "interrupted");
        lines.AddRange(codes.Render(width, header: false));
        lines.Add("");
        lines.Add(Theme.Bold("Environment"));
        var env = new Table().Add("").Add("", wrap: true);
        env.Row("OBLITERATOR_CONFIG_DIR", "Keep preferences and activity here instead of the desktop app's folder");
        env.Row("NO_COLOR", "Turn colour off (FORCE_COLOR turns it on)");
        env.Row("OBLITERATOR_ASCII", "Set to 1 to draw with ASCII characters only");
        lines.AddRange(env.Render(width, header: false));
        return lines;
    }

    public static List<string> ForCommand(CommandSpec c, int width)
    {
        string usage = $"{Product.Command} {DisplayName(c)}" + (c.Options.Count > 0 ? " [options]" : "");
        // Commands are never wrapped, so they can be copied as they are.
        var lines = Text.Width("Usage: " + usage) <= width
            ? new List<string> { Theme.Bold("Usage: ") + usage }
            : new List<string> { Theme.Bold("Usage:"), "  " + usage };
        lines.Add("");
        lines.AddRange(Text.Wrap(c.Summary, Math.Max(20, width - 1)));
        if (c.Description is { } description)
        {
            lines.Add("");
            lines.AddRange(Text.Wrap(description, Math.Clamp(width - 1, 20, 100)));
        }
        if (c.Options.Count > 0)
        {
            lines.Add("");
            lines.Add(Theme.Bold("Options"));
            lines.AddRange(OptionTable(c.Options, width));
        }
        if (c.Examples.Count > 0)
        {
            lines.Add("");
            lines.Add(Theme.Bold("Examples"));
            lines.AddRange(c.Examples.Select(e => "  " + Theme.Accented(e)));
        }
        return lines;
    }

    private static List<string> OptionTable(IReadOnlyList<OptionSpec> options, int width)
    {
        var table = new Table().Add("").Add("", wrap: true);
        foreach (var o in options) table.Row(o.Display, o.Help);
        return table.Render(width, header: false);
    }
}
