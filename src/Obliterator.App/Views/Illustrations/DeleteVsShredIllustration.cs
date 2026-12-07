using Avalonia;
using Avalonia.Media;

namespace Obliterator.App.Views.Illustrations;

/// <summary>
/// "Why it matters": one file, deleted the usual way on the top disk and shredded on the bottom one, then a
/// recovery app scanning both. Deleting only marks the blocks as free, so the scan rebuilds the file; after
/// shredding it finds nothing but noise.
/// </summary>
public sealed class DeleteVsShredIllustration : Illustration
{
    private const int Columns = 16, Rows = 3;
    private const double Cell = 23, Gap = 4, GridX = 6, GridTop = 30, PanelHeight = 160;
    private const double GridWidth = Columns * (Cell + Gap) - Gap, GridHeight = Rows * (Cell + Gap) - Gap;

    // Timeline, in seconds.
    private const double DeleteAt = 1.4, OverwriteEnd = 3.4, ScanStart = 4.0, ScanEnd = 6.4, ResultAt = 6.6;

    /// <summary>Blocks holding the example file, in disk order, which is also the order they're overwritten in.</summary>
    private static readonly int[] FileBlocks = [2, 3, 4, 5, 6, 19, 20, 21, 22, 27, 28, 40, 41, 42];
    /// <summary>Blocks used by other files, so the disk doesn't look empty.</summary>
    private static readonly HashSet<int> OtherBlocks = [0, 1, 8, 9, 10, 13, 14, 16, 17, 24, 25, 31, 33, 34, 35, 44, 45, 47];

    protected override Size DesignSize => new(440, PanelHeight + 136);
    protected override double CycleSeconds => 10.5;

    protected override void DrawFrame(DrawingContext ctx, double t)
    {
        DrawPanel(ctx, 0, shredded: false, t);
        ctx.DrawRectangle(Colors.Hairline, null, new Rect(0, PanelHeight - 16, 440, 1));
        DrawPanel(ctx, PanelHeight, shredded: true, t);
    }

    private void DrawPanel(DrawingContext ctx, double top, bool shredded, double t)
    {
        var c = Colors;
        Text(ctx, shredded ? "Shredded with Obliterator" : "Deleted the usual way", GridX, top, 13, c.Text, FontWeight.SemiBold);
        var (status, tone) = Status(shredded, t);
        Pill(ctx, status, GridX + GridWidth, top - 2, tone);

        double gridTop = top + GridTop;
        double scanX = ScanX(t);
        for (int i = 0; i < Columns * Rows; i++)
        {
            var cell = new Rect(GridX + i % Columns * (Cell + Gap), gridTop + i / Columns * (Cell + Gap), Cell, Cell);
            int order = Array.IndexOf(FileBlocks, i);
            if (order < 0)
                ctx.DrawRectangle(OtherBlocks.Contains(i) ? c.HairlineStrong : c.Sunken, Pen(c.Hairline), cell, 3, 3);
            else if (shredded)
                DrawShreddedBlock(ctx, cell, i, order, t, scanX);
            else
                DrawDeletedBlock(ctx, cell, t, scanX);
        }

        if (t >= ScanStart && t <= ScanEnd)
        {
            // The recovery app's read head, with a short glow trailing behind it.
            using (ctx.PushOpacity(0.16))
                ctx.DrawRectangle(c.Warning, null, new Rect(scanX - 22, gridTop - 6, 22, GridHeight + 12), 2, 2);
            ctx.DrawLine(Pen(c.Warning, 2), new Point(scanX, gridTop - 8), new Point(scanX, gridTop + GridHeight + 8));
        }

        Text(ctx, Caption(shredded, t), GridX, gridTop + GridHeight + 12, 12, c.TextSecondary);
    }

    private void DrawDeletedBlock(DrawingContext ctx, Rect cell, double t, double scanX)
    {
        var c = Colors;
        if (t < DeleteAt)
            ctx.DrawRectangle(c.Accent, null, cell, 3, 3);
        else if (cell.Center.X <= scanX)
            ctx.DrawRectangle(c.Danger, null, cell, 3, 3); // read back by the recovery app
        else
            ctx.DrawRectangle(c.AccentSoft, Pen(c.Accent, 1.2, dashed: true), cell.Deflate(0.6), 3, 3); // "free", contents intact
    }

    private void DrawShreddedBlock(DrawingContext ctx, Rect cell, int index, int order, double t, double scanX)
    {
        var c = Colors;
        double writtenAt = DeleteAt + (order + 0.5) * (OverwriteEnd - DeleteAt) / FileBlocks.Length;
        if (t < writtenAt)
        {
            ctx.DrawRectangle(c.Accent, null, cell, 3, 3);
            return;
        }

        // The noise churns while it is being written and again while the scan reads it.
        bool churning = t - writtenAt < 0.25 || Math.Abs(cell.Center.X - scanX) < 16;
        int seed = churning ? (int)(t * 14) : 0;
        ctx.DrawRectangle(c.Sunken, Pen(c.Hairline), cell, 3, 3);
        double sub = (Cell - 4) / 3;
        for (int k = 0; k < 9; k++)
        {
            var brush = c.Noise[(int)(Hash(index, k, seed) % (uint)c.Noise.Count)];
            ctx.DrawRectangle(brush, null, new Rect(cell.X + 2 + k % 3 * sub, cell.Y + 2 + k / 3 * sub, sub, sub));
        }

        double flash = 1 - Progress(t, writtenAt, writtenAt + 0.3);
        if (flash > 0)
            using (ctx.PushOpacity(flash * 0.8))
                ctx.DrawRectangle(c.Accent, null, cell, 3, 3);
    }

    private static double ScanX(double t) =>
        t < ScanStart ? double.NegativeInfinity
        : GridX - 8 + (GridWidth + 16) * EaseInOut(Progress(t, ScanStart, ScanEnd));

    private static (string Text, Tone Tone) Status(bool shredded, double t)
    {
        if (t < DeleteAt) return ("On disk", Tone.Neutral);
        if (!shredded)
            return t < ScanStart ? ("Deleted", Tone.Neutral)
                : t < ResultAt ? ("Scanning…", Tone.Warning)
                : ("Recovered", Tone.Danger);
        return t < OverwriteEnd ? ("Overwriting…", Tone.Accent)
            : t < ScanStart ? ("Shredded", Tone.Accent)
            : t < ResultAt ? ("Scanning…", Tone.Warning)
            : ("Nothing found", Tone.Success);
    }

    private static string Caption(bool shredded, double t)
    {
        if (t >= ScanStart && t < ResultAt) return "A recovery app reads the free space…";
        if (!shredded)
            return t < DeleteAt ? "The file's contents sit in blocks on the disk."
                : t < ScanStart ? "Deleting removes the name. The blocks are only marked free."
                : "…and puts the file back together.";
        return t < DeleteAt ? "The same file, shredded instead."
            : t < ScanStart ? "Every block is overwritten before the file is removed."
            : "…and finds only random noise.";
    }
}
