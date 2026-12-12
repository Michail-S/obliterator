using Obliterator.Cli.Commands;
using Obliterator.Cli.Interactive;
using Obliterator.Cli.Terminal;
using Obliterator.Cli.UI;

namespace Obliterator.Cli;

internal static class Program
{
    public static int Main(string[] argv)
    {
        var args = argv.ToList();
        GlobalOptions globals;
        try { globals = CommandLine.ExtractGlobals(args); }
        catch (UsageException ex)
        {
            // Before the terminal is set up, so plain text.
            Console.Error.WriteLine("error: " + ex.Message);
            return ExitCodes.Usage;
        }

        using var signals = Signals.Install();
        using var terminal = new SystemTerminal(globals.Color, globals.Ascii, signals);
        Theme.Configure(terminal.Caps);
        // The second Ctrl+C during an operation, and any exit path: never leave the cursor hidden or colours on.
        signals.ForceQuit = () =>
        {
            terminal.Restore();
            Environment.Exit(ExitCodes.Interrupted);
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => terminal.Restore();

        try
        {
            return Dispatch(new CliContext(terminal, signals), args, globals);
        }
        finally
        {
            terminal.Out.Flush();
            terminal.Err.Flush();
            terminal.Restore();
        }
    }

    /// <summary>Runs what the command line asks for and turns every failure into a message and an exit code.</summary>
    internal static int Dispatch(CliContext ctx, List<string> args, GlobalOptions globals)
    {
        try
        {
            if (globals.Version)
            {
                ctx.Line($"{Product.Command} {Product.Version}");
                return ExitCodes.Ok;
            }
            if (args.Count == 0)
            {
                if (!globals.Help && ctx.Term.CanPrompt) return Shell.Run(ctx);
                Shared.Print(ctx, Registry.Overview(Shared.Width(ctx)));
                return globals.Help ? ExitCodes.Ok : ExitCodes.Usage;
            }
            if (globals.Help)
            {
                var (command, _) = CommandLine.Resolve(Registry.All, args);
                Shared.Print(ctx, command == Registry.HelpSpec ? Registry.Overview(Shared.Width(ctx)) : Registry.ForCommand(command, Shared.Width(ctx)));
                return ExitCodes.Ok;
            }
            var parsed = CommandLine.Parse(Registry.All, args);
            return parsed.Command.Run(ctx, parsed);
        }
        catch (UsageException ex)
        {
            ctx.Error(ex.Message);
            ctx.Hint(ex.Command is null
                ? $"Run '{Product.Command} help' for the list of commands."
                : $"Run '{Product.Command} help {ex.Command}' for its options.");
            return ExitCodes.Usage;
        }
        catch (UserQuitException)
        {
            return ExitCodes.Interrupted;
        }
        catch (OperationCanceledException)
        {
            ctx.Error("Stopped.");
            return ExitCodes.Interrupted;
        }
        catch (Exception ex)
        {
            ctx.Error(Text.Safe(ex.Message));
            if (Environment.GetEnvironmentVariable("OBLITERATOR_DEBUG") == "1") ctx.Term.Err.WriteLine(Text.Safe(ex.ToString()));
            else ctx.Hint("Set OBLITERATOR_DEBUG=1 to see the details.");
            PauseIfOwnWindow(ctx);
            return ExitCodes.Failed;
        }
    }

    /// <summary>
    /// Started by double-clicking (the console window is ours alone), the window would close before the error
    /// could be read.
    /// </summary>
    private static void PauseIfOwnWindow(CliContext ctx)
    {
        if (!OperatingSystem.IsWindows() || !ctx.Term.CanPrompt || !WinConsole.OwnsConsole()) return;
        try { Prompts.Pause(new Ui(ctx.Term), "Press any key to close"); }
        catch (UserQuitException) { }
    }
}
