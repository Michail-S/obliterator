using Avalonia;
using Avalonia.Media;
using Obliterator.Core;

namespace Obliterator.App.Views.Illustrations;

/// <summary>
/// Plays the overwrite passes of <see cref="Method"/> over a strip of bytes, using the pass sequence the engine
/// would actually write (<see cref="WipeMethod.CreatePasses"/>), then the read-back when <see cref="Verify"/> is
/// on. Passes are shorter the more there are, so a 35-pass method visibly takes longer than a one-pass one.
/// </summary>
public sealed class OverwritePassesIllustration : Illustration
{
    public static readonly StyledProperty<WipeMethod?> MethodProperty =
        AvaloniaProperty.Register<OverwritePassesIllustration, WipeMethod?>(nameof(Method));

    public static readonly StyledProperty<bool> VerifyProperty =
        AvaloniaProperty.Register<OverwritePassesIllustration, bool>(nameof(Verify), true);

    public WipeMethod? Method
    {
        get => GetValue(MethodProperty);
        set => SetValue(MethodProperty, value);
    }

    public bool Verify
    {
        get => GetValue(VerifyProperty);
        set => SetValue(VerifyProperty, value);
    }

    private const int Columns = 16, Rows = 3, ByteCount = Columns * Rows;
    private const double Lead = 0.7, VerifyTime = 1.0, Hold = 1.8, CardTop = 28, TrackTop = 142;

    /// <summary>The start of a camera JPEG (SOI, APP1 "Exif", big-endian TIFF header, first IFD entries).</summary>
    private static readonly byte[] Original =
    [
        0xFF, 0xD8, 0xFF, 0xE1, 0x1C, 0x45, 0x45, 0x78, 0x69, 0x66, 0x00, 0x00, 0x4D, 0x4D, 0x00, 0x2A,
        0x00, 0x00, 0x00, 0x08, 0x00, 0x0B, 0x01, 0x0F, 0x00, 0x02, 0x00, 0x00, 0x00, 0x06, 0x00, 0x00,
        0x00, 0x92, 0x01, 0x10, 0x00, 0x02, 0x00, 0x00, 0x00, 0x0E, 0x00, 0x00, 0x00, 0x98, 0x01, 0x12,
    ];

    private IReadOnlyList<WipePass> _passes = [];

    static OverwritePassesIllustration()
    {
        AffectsRender<OverwritePassesIllustration>(VerifyProperty);
    }

    protected override Size DesignSize => new(440, 206);

    /// <summary>Seconds per pass: a few passes play slowly enough to read, 35 race by.</summary>
    private double PassTime => _passes.Count switch { <= 3 => 1.0, <= 7 => 0.5, var n => 3.2 / n };

    private double PassesEnd => Lead + _passes.Count * PassTime;

    // The read-back always has its slot, so switching Verify mid-loop doesn't make the loop jump.
    protected override double CycleSeconds => PassesEnd + VerifyTime + Hold;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == MethodProperty)
        {
            // A fresh sequence each time, like the engine: DoD ECE picks new characters, Gutmann reshuffles.
            _passes = Method?.CreatePasses() ?? [];
            Restart();
        }
    }

    protected override void DrawFrame(DrawingContext ctx, double t)
    {
        if (_passes.Count == 0) return;
        var c = Colors;
        int n = _passes.Count;
        int pass = t < Lead ? -1 : Math.Min(n, (int)((t - Lead) / PassTime));
        double passProgress = pass >= 0 && pass < n ? Progress(t, Lead + pass * PassTime, Lead + (pass + 0.85) * PassTime) : 1;

        // Header: what is being written right now.
        string title, detail;
        if (pass < 0) (title, detail) = ("Your file's data", "before shredding");
        else if (pass < n) (title, detail) = ($"Pass {pass + 1} of {n}", Describe(_passes[pass]));
        else (title, detail) = (Verify ? "Read back and verified" : "Overwritten", Verify ? "every byte matches the last pass" : "verification is off");
        Text(ctx, title, 0, 0, 13.5, c.Text, FontWeight.SemiBold);
        Text(ctx, detail, TextWidth(title, 13.5, FontWeight.SemiBold) + 8, 0.5, 13, c.TextSecondary);

        DrawBytes(ctx, t, pass, passProgress);
        DrawTrack(ctx, pass, passProgress);
        DrawVerify(ctx, t);
    }

    private void DrawBytes(DrawingContext ctx, double t, int pass, double passProgress)
    {
        var c = Colors;
        int n = _passes.Count;
        ctx.DrawRectangle(c.Sunken, Pen(c.Hairline), new Rect(0.5, CardTop, 439, 98), 8, 8);

        // The read-back sweeps down the rows after the last pass.
        double verify = Progress(t, PassesEnd, PassesEnd + VerifyTime);
        if (Verify && verify is > 0 and < 1)
        {
            int row = Math.Min(Rows - 1, (int)(verify * Rows));
            ctx.DrawRectangle(c.AccentSoft, null, new Rect(8, CardTop + 9 + row * 26, 424, 24), 4, 4);
        }

        for (int i = 0; i < ByteCount; i++)
        {
            int written = pass < 0 ? 0 : pass >= n ? ByteCount : (int)(passProgress * ByteCount);
            byte value;
            IBrush brush;
            if (pass < 0) (value, brush) = (Original[i], c.Text);
            else if (pass >= n) (value, brush) = (ByteOf(n - 1, i), Verify && verify >= 1 ? c.Success : c.Accent);
            else if (i < written) (value, brush) = (ByteOf(pass, i), c.Accent);
            else (value, brush) = (pass == 0 ? Original[i] : ByteOf(pass - 1, i), pass == 0 ? c.Text : c.TextSecondary);

            Text(ctx, value.ToString("X2"), 16 + i % Columns * 25.6, CardTop + 13 + i / Columns * 26, 12, brush, mono: true);
        }
    }

    /// <summary>One segment per pass, filling as it is written; short labels when there are few enough to read.</summary>
    private void DrawTrack(DrawingContext ctx, int pass, double passProgress)
    {
        var c = Colors;
        int n = _passes.Count;
        double gap = n <= 8 ? 6 : 2;
        double width = (440 - (n - 1) * gap) / n;
        for (int k = 0; k < n; k++)
        {
            var segment = new Rect(k * (width + gap), TrackTop, width, 8);
            ctx.DrawRectangle(c.Hairline, null, segment, 2, 2);
            double fill = k < pass ? 1 : k == pass ? passProgress : 0;
            if (fill > 0) ctx.DrawRectangle(c.Accent, null, segment.WithWidth(width * fill), 2, 2);
            if (n <= 8)
                Text(ctx, ShortLabel(_passes[k]), segment.Center.X, TrackTop + 14, 10.5, k == pass ? c.Text : c.TextTertiary,
                    FontWeight.SemiBold, mono: true, align: Align.Center);
        }
        if (n > 8)
        {
            int random = _passes.Count(p => p.IsRandom);
            Text(ctx, $"{n} passes: {random} random, {n - random} fixed patterns", 0, TrackTop + 14, 11, c.TextTertiary);
        }
    }

    private void DrawVerify(DrawingContext ctx, double t)
    {
        var c = Colors;
        double y = TrackTop + 42;
        if (!Verify)
        {
            Text(ctx, "Verification off: the result isn't read back.", 0, y, 12, c.TextTertiary);
            return;
        }
        double p = Progress(t, PassesEnd, PassesEnd + VerifyTime);
        if (p >= 1)
        {
            Icon(ctx, "IconCheck", 0, y, 15, c.Success, 2.2);
            Text(ctx, "Read straight from the disk and compared", 22, y, 12, c.Success, FontWeight.SemiBold);
        }
        else
            Text(ctx, p > 0 ? "Reading back from the disk…" : "Then read back from the disk to check it", 0, y, 12, p > 0 ? c.Text : c.TextTertiary);
    }

    private byte ByteOf(int pass, int index) => _passes[pass].Pattern is { } pattern
        ? pattern[index % pattern.Length]
        : (byte)Hash(index, pass, 31);

    private static string Describe(WipePass pass) => pass.Pattern switch
    {
        null => "random data",
        [0x00] => "zeros (0x00)",
        [0xFF] => "ones (0xFF)",
        [var b] => $"the byte 0x{b:X2}",
        var p => "pattern " + string.Join(' ', p.Select(b => b.ToString("X2"))),
    };

    private static string ShortLabel(WipePass pass) => pass.Pattern switch
    {
        null => "rnd",
        [var b] => b.ToString("X2"),
        var p => p[0].ToString("X2") + "…",
    };
}
