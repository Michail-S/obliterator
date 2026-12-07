using System.Text;
using Avalonia;
using Avalonia.Media;

namespace Obliterator.App.Views.Illustrations;

/// <summary>
/// "How it works": a file card goes through the four stages the engine runs for every file. Its bytes are
/// overwritten, read back row by row, its name is replaced with random characters (same length, then a single
/// character, as <c>FileWiper.ObfuscateName</c> does) and its timestamps reset, and only then is it removed.
/// </summary>
public sealed class ShredPipelineIllustration : Illustration
{
    private const int BytesPerRow = 8, RowCount = 6, ByteCount = BytesPerRow * RowCount;
    private const double CardTop = 44, CardHeight = 236, RowTop = 116, RowHeight = 26;
    private const string FileName = "tax-return-2025.pdf";
    private const string NameAlphabet = "abcdefghijkmnopqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ0123456789";

    // Timeline, in seconds.
    private const double OverwriteStart = 0.9, OverwriteEnd = 3.7, VerifyEnd = 5.5, ScrubAt = 5.7,
        RenameEnd = 8.1, RemoveEnd = 9.2, ScrambleTime = 0.3;
    private static readonly double[] RenameAt = [5.9, 6.5, 7.1, 7.7];

    private static readonly string[] Stages = ["Overwrite", "Verify", "Rename", "Remove"];

    /// <summary>The start of a real PDF, so the "before" dump looks like a file rather than filler.</summary>
    private static readonly byte[] Original = Encoding.Latin1.GetBytes(
        "%PDF-1.7\n%âãÏÓ\n1 0 obj\n<</Type/Catalog/Pages 2 0 R>>\nendobj")[..ByteCount];

    private static readonly string ScrubbedDate = OperatingSystem.IsWindows() ? "1 Jan 1601, 00:00" : "1 Jan 1970, 00:00";

    protected override Size DesignSize => new(440, 318);
    protected override double CycleSeconds => 12;

    protected override void DrawFrame(DrawingContext ctx, double t)
    {
        DrawStages(ctx, t);

        if (t < RenameEnd + 0.2)
            DrawCard(ctx, t);
        else if (t < RemoveEnd)
        {
            // Removal: the card shrinks a little and fades away.
            double p = EaseInOut(Progress(t, RenameEnd + 0.2, RemoveEnd));
            var center = new Vector(220, CardTop + CardHeight / 2);
            double scale = Lerp(1, 0.96, p);
            using (ctx.PushOpacity(1 - p))
            using (ctx.PushTransform(Matrix.CreateTranslation(-center) * Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(center)))
                DrawCard(ctx, t);
        }
        else
        {
            var c = Colors;
            ctx.DrawRectangle(null, Pen(c.HairlineStrong, 1.2, dashed: true), new Rect(0.5, CardTop, 439, CardHeight), 8, 8);
            double p = EaseOut(Progress(t, RemoveEnd, RemoveEnd + 0.5));
            using (ctx.PushOpacity(p))
            {
                Text(ctx, "Gone.", 220, CardTop + CardHeight / 2 - 22, 20, c.TextSecondary, FontWeight.Bold, align: Align.Center);
                Text(ctx, "No contents, no name, no timestamps.", 220, CardTop + CardHeight / 2 + 8, 12.5, c.TextTertiary, align: Align.Center);
            }
        }

        Text(ctx, Caption(t), 220, CardTop + CardHeight + 20, 12.5, Colors.TextSecondary, align: Align.Center);
    }

    /// <summary>The four stage chips along the top; the current one is filled, finished ones get a check.</summary>
    private void DrawStages(DrawingContext ctx, double t)
    {
        var c = Colors;
        int current = t < OverwriteStart ? -1 : t < OverwriteEnd ? 0 : t < VerifyEnd ? 1 : t < RenameEnd ? 2 : t < RemoveEnd ? 3 : Stages.Length;
        const double width = 98, gap = 16;
        for (int i = 0; i < Stages.Length; i++)
        {
            var chip = new Rect(i * (width + gap), 0, width, 28);
            if (i > 0)
                ctx.DrawLine(Pen(i <= current ? c.Accent : c.Hairline, 1.5), new Point(chip.X - gap + 3, 14), new Point(chip.X - 3, 14));

            IBrush foreground;
            if (i == current)
            {
                ctx.DrawRectangle(c.Ink, null, chip, 14, 14);
                foreground = c.OnInk;
            }
            else if (i < current)
            {
                ctx.DrawRectangle(c.AccentSoft, null, chip, 14, 14);
                foreground = c.Accent;
            }
            else
            {
                ctx.DrawRectangle(null, Pen(c.Hairline, 1.2), chip.Deflate(0.6), 14, 14);
                foreground = c.TextTertiary;
            }

            double labelWidth = TextWidth(Stages[i], 12, FontWeight.SemiBold);
            double left = chip.Center.X - (labelWidth + 18) / 2;
            if (i < current)
                Icon(ctx, "IconCheck", left, 7, 13, foreground, 2.2);
            else
                Text(ctx, (i + 1).ToString(), left + 6, 6, 12, foreground, FontWeight.Bold, align: Align.Center);
            Text(ctx, Stages[i], left + 18, 6, 12, foreground, FontWeight.SemiBold);
        }
    }

    private void DrawCard(DrawingContext ctx, double t)
    {
        var c = Colors;
        ctx.DrawRectangle(c.Sunken, Pen(c.Hairline), new Rect(0.5, CardTop, 439, CardHeight), 8, 8);

        Icon(ctx, "IconFile", 16, CardTop + 15, 18, c.TextSecondary);
        Text(ctx, CurrentName(t), 42, CardTop + 14, 13, c.Text, FontWeight.SemiBold, mono: true);
        Text(ctx, "1.8 MB", 424, CardTop + 15, 12, c.TextSecondary, align: Align.Right);
        bool scrubbed = t >= ScrubAt;
        Text(ctx, "Modified " + (scrubbed ? ScrubbedDate : "14 Mar 2026, 09:41"), 42, CardTop + 36, 11.5,
            scrubbed ? c.Accent : c.TextTertiary);
        ctx.DrawRectangle(c.Hairline, null, new Rect(12, CardTop + 60, 416, 1));

        int written = t < OverwriteStart ? 0 : (int)Math.Min(ByteCount, Progress(t, OverwriteStart, OverwriteEnd) * (ByteCount + 1));
        double verifyProgress = Progress(t, OverwriteEnd, VerifyEnd);
        int verifiedRows = (int)(verifyProgress * RowCount + 1e-9);
        bool verifying = t >= OverwriteEnd && t < VerifyEnd;

        for (int row = 0; row < RowCount; row++)
        {
            double y = RowTop + row * RowHeight;
            if (verifying && row == verifiedRows)
                ctx.DrawRectangle(c.AccentSoft, null, new Rect(8, y - 5, 424, RowHeight - 2), 4, 4);

            Text(ctx, (row * BytesPerRow).ToString("X4"), 16, y, 12, c.TextTertiary, mono: true);
            for (int col = 0; col < BytesPerRow; col++)
            {
                int i = row * BytesPerRow + col;
                bool isNew = i < written;
                byte value = isNew ? (byte)Hash(i, 77) : Original[i];
                var brush = isNew ? c.Accent : c.Text;
                double x = 64 + col * 30;
                if (i == written && t >= OverwriteStart && t < OverwriteEnd)
                    ctx.DrawRectangle(c.Accent, null, new Rect(x - 1, y + 17, 18, 2)); // the write head
                Text(ctx, value.ToString("X2"), x, y, 12.5, brush, mono: true);
                char ch = value is >= 0x20 and < 0x7F ? (char)value : '.';
                Text(ctx, ch.ToString(), 314 + col * 9, y, 12.5, isNew ? c.TextTertiary : c.TextSecondary, mono: true);
            }

            if (t >= OverwriteEnd && row < verifiedRows)
                Icon(ctx, "IconCheck", 404, y + 1, 15, c.Success, 2.2);
        }
    }

    /// <summary>The file name at time <paramref name="t"/>: original, then each rename with a brief scramble.</summary>
    private static string CurrentName(double t)
    {
        int done = RenameAt.Count(at => t >= at + ScrambleTime);
        int scrambling = Array.FindIndex(RenameAt, at => t >= at && t < at + ScrambleTime);
        if (scrambling >= 0) return RandomName(LengthOf(scrambling), seed: 1000 + (int)(t * 30));
        return done == 0 ? FileName : RandomName(LengthOf(done - 1), seed: done);
    }

    // The engine renames to random names of the same length, then once more to a single character.
    private static int LengthOf(int rename) => rename == RenameAt.Length - 1 ? 1 : FileName.Length;

    private static string RandomName(int length, int seed)
    {
        var chars = new char[length];
        for (int i = 0; i < length; i++) chars[i] = NameAlphabet[(int)(Hash(seed, i, 5) % (uint)NameAlphabet.Length)];
        return new string(chars);
    }

    private static string Caption(double t)
    {
        if (t < OverwriteStart) return "A file, as it sits on the disk.";
        if (t < OverwriteEnd) return "Every byte is overwritten with random data…";
        if (t < VerifyEnd) return "…then read back from the disk and checked, block by block.";
        if (t < RenameEnd)
        {
            int pass = Math.Clamp(RenameAt.Count(at => t >= at), 1, RenameAt.Length);
            return $"The name is replaced with random characters ({pass} of {RenameAt.Length}) and the dates reset.";
        }
        if (t < RemoveEnd) return "Only then is the file removed.";
        return "Recovery tools have nothing left to read.";
    }
}
