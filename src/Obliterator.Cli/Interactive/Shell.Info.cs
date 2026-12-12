using Obliterator.Cli.Commands;
using Obliterator.Cli.Terminal;

namespace Obliterator.Cli.Interactive;

internal sealed partial class Shell
{
    private void HealthScreen()
    {
        Print(["", "  " + Theme.Title("Health check")]);
        List<DoctorCommand.Check> checks;
        try { checks = DoctorCommand.RunChecks(_ctx, quiet: false, print: line => Print([line]), keysCancel: true); }
        catch (OperationCanceledException)
        {
            Print(["  " + Theme.Dim("Stopped."), ""]);
            return;
        }
        int failed = checks.Count(c => c.Status == DoctorCommand.Status.Fail);
        Print(
        [
            "",
            failed == 0 ? $"  {Theme.CheckMark} Everything checks out." : $"  {Theme.CrossMark} {Core.Format.Count(failed, "check")} failed.",
            "",
        ]);
    }

    private void ActivityScreen()
    {
        Print(["", "  " + Theme.Title("Activity"), "", .. InfoCommands.ActivityLines(_ctx.Store.Activity, 15, _ui.Width), ""]);
    }
}
