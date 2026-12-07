using Avalonia;
using Avalonia.Media;
using Obliterator.Core.Settings;

namespace Obliterator.App.Views.Illustrations;

/// <summary>
/// What happens to a deleted file under each trash autopilot mode: it travels from "you delete it" into the bin,
/// waits there as long as the mode says, and is then either shredded or, with autopilot off, emptied the usual
/// way and left recoverable.
/// </summary>
public sealed class BinTimelineIllustration : Illustration
{
    public static readonly StyledProperty<TrashMode> ModeProperty =
        AvaloniaProperty.Register<BinTimelineIllustration, TrashMode>(nameof(Mode));

    public static readonly StyledProperty<string> BinNameProperty =
        AvaloniaProperty.Register<BinTimelineIllustration, string>(nameof(BinName), "Recycle Bin");

    /// <summary>Second line under the bin, e.g. "Restorable for 7 days".</summary>
    public static readonly StyledProperty<string> HoldTextProperty =
        AvaloniaProperty.Register<BinTimelineIllustration, string>(nameof(HoldText), "");

    public TrashMode Mode
    {
        get => GetValue(ModeProperty);
        set => SetValue(ModeProperty, value);
    }

    public string BinName
    {
        get => GetValue(BinNameProperty);
        set => SetValue(BinNameProperty, value);
    }

    public string HoldText
    {
        get => GetValue(HoldTextProperty);
        set => SetValue(HoldTextProperty, value);
    }

    private const double StationY = 62, Radius = 30, Travel = 0.8, ShredTime = 0.7, Hold = 2.2;
    private static readonly double[] StationX = [56, 220, 384];

    static BinTimelineIllustration()
    {
        AffectsRender<BinTimelineIllustration>(BinNameProperty, HoldTextProperty);
    }

    protected override Size DesignSize => new(440, 170);

    private const double Arrive = 0.3 + Travel;

    /// <summary>When the file leaves the bin: a moment for instant mode, the "grace period" otherwise.</summary>
    private double Leave => Mode switch
    {
        TrashMode.Instant => Arrive + 0.6,
        TrashMode.Off => Arrive + 2.0,
        _ => Arrive + 3.0,
    };

    private double Done => Leave + Travel;

    protected override double CycleSeconds => Done + ShredTime + Hold;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ModeProperty) Restart();
    }

    protected override void DrawFrame(DrawingContext ctx, double t)
    {
        var c = Colors;
        bool shreds = Mode != TrashMode.Off;
        bool inBin = t >= Arrive && t < Leave;
        bool arrived = t >= Done;

        DrawConnector(ctx, 0, Progress(t, 0.3, Arrive), dashed: false);
        DrawConnector(ctx, 1, Progress(t, Leave, Done), dashed: !shreds);

        DrawStation(ctx, 0, "IconFile", Tone.Neutral, highlighted: t < Arrive);
        DrawStation(ctx, 1, "IconTrash", Tone.Accent, highlighted: inBin);
        Tone end = !arrived ? Tone.Neutral : shreds ? Tone.Success : Tone.Warning;
        DrawStation(ctx, 2, shreds ? "IconShred" : "IconAlert", end, highlighted: arrived);

        DrawLabel(ctx, 0, "You delete a file", "holiday-photo.jpg", c.TextTertiary, mono: true);
        DrawLabel(ctx, 1, BinName, HoldText, c.TextSecondary);
        if (shreds) DrawLabel(ctx, 2, "Shredded", "Nothing to recover", arrived ? c.Success : c.TextSecondary);
        else DrawLabel(ctx, 2, "Emptied the usual way", "Still recoverable", arrived ? c.Warning : c.TextSecondary);

        if (inBin)
        {
            // A badge on the bin while the file waits in it, and, for timed modes, the time running out.
            ctx.DrawEllipse(c.Ink, null, new Point(StationX[1] + 21, StationY - 21), 9, 9);
            Text(ctx, "1", StationX[1] + 21, StationY - 29, 11, c.OnInk, FontWeight.Bold, align: Align.Center);
            if (Mode is TrashMode.OlderThan or TrashMode.Interval)
            {
                var track = new Rect(StationX[1] - 60, StationY + 88, 120, 4);
                ctx.DrawRectangle(c.Hairline, null, track, 2, 2);
                ctx.DrawRectangle(c.Accent, null, track.WithWidth(120 * Progress(t, Arrive, Leave)), 2, 2);
            }
        }

        DrawToken(ctx, t, shreds);
    }

    private void DrawConnector(DrawingContext ctx, int from, double progress, bool dashed)
    {
        var c = Colors;
        double x0 = StationX[from] + Radius + 8, x1 = StationX[from + 1] - Radius - 8;
        ctx.DrawLine(Pen(c.HairlineStrong, 1.5, dashed: true), new Point(x0, StationY), new Point(x1, StationY));
        if (progress > 0)
            ctx.DrawLine(Pen(dashed ? c.Warning : c.Accent, 2, dashed), new Point(x0, StationY), new Point(Lerp(x0, x1, progress), StationY));
    }

    private void DrawStation(DrawingContext ctx, int index, string icon, Tone tone, bool highlighted)
    {
        var c = Colors;
        var center = new Point(StationX[index], StationY);
        var (soft, strong) = highlighted && tone != Tone.Neutral ? c.ToneBrushes(tone) : (c.Sunken, c.TextSecondary);
        ctx.DrawEllipse(soft, Pen(highlighted ? strong : c.Hairline, highlighted ? 2 : 1.2), center, Radius, Radius);
        Icon(ctx, icon, center.X - 12, center.Y - 12, 24, highlighted ? strong : c.TextSecondary);
    }

    private void DrawLabel(DrawingContext ctx, int index, string title, string detail, IBrush detailBrush, bool mono = false)
    {
        Text(ctx, title, StationX[index], StationY + Radius + 14, 12.5, Colors.Text, FontWeight.SemiBold, align: Align.Center);
        Text(ctx, detail, StationX[index], StationY + Radius + 33, mono ? 11 : 11.5, detailBrush, mono: mono, align: Align.Center);
    }

    /// <summary>The file itself: travels along the connectors and, at the end, is shredded into strips or left whole.</summary>
    private void DrawToken(DrawingContext ctx, double t, bool shreds)
    {
        var c = Colors;
        const double w = 16, h = 20;
        double x;
        if (t < 0.3 || (t >= Arrive && t < Leave)) return;           // at a station (shown by its icon/badge)
        if (t < Arrive) x = Lerp(StationX[0] + Radius + 8, StationX[1] - Radius - 8, EaseInOut(Progress(t, 0.3, Arrive)));
        else if (t < Done) x = Lerp(StationX[1] + Radius + 8, StationX[2] - Radius - 8, EaseInOut(Progress(t, Leave, Done)));
        else x = StationX[2] - Radius - 8;

        double top = StationY - h / 2;
        if (t < Done || !shreds)
        {
            var body = new Rect(x - w / 2, top, w, h);
            ctx.DrawRectangle(shreds || t < Done ? c.Accent : c.Warning, null, body, 3, 3);
            ctx.DrawLine(Pen(c.OnInk, 1.4), new Point(body.X + 4, top + 8), new Point(body.Right - 4, top + 8));
            ctx.DrawLine(Pen(c.OnInk, 1.4), new Point(body.X + 4, top + 12), new Point(body.Right - 6, top + 12));
            return;
        }

        // Shredded: four strips drop away and fade, like the logo.
        double p = EaseOut(Progress(t, Done, Done + ShredTime));
        using (ctx.PushOpacity(1 - p))
            for (int k = 0; k < 4; k++)
            {
                double drop = p * (14 + 8 * (k % 2) + 3 * k);
                ctx.DrawRectangle(c.Accent, null, new Rect(x - w / 2 + k * 4 + 0.5, top + drop, 3, h), 1, 1);
            }
    }
}
