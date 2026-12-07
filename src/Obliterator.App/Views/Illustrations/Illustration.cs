using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Obliterator.App.Views.Illustrations;

/// <summary>Colour roles for pills and highlights, mapped onto the theme's soft/strong brush pairs.</summary>
public enum Tone { Neutral, Accent, Success, Warning, Danger }

/// <summary>
/// Base for the animated onboarding illustrations. A subclass draws one frame of a looping story on a fixed
/// design canvas; this class scales the canvas to fit, runs the frame loop only while the control is in the
/// visual tree, fades each loop in and out, and resolves theme colours once per theme change rather than on
/// every frame.
/// </summary>
public abstract class Illustration : Control
{
    private const double MaxScale = 1.3, FadeIn = 0.35, FadeOut = 0.5;

    private readonly Dictionary<TextKey, FormattedText> _texts = new();
    private readonly Dictionary<(IBrush, double, bool), IPen> _pens = new();
    private Palette? _palette;
    private TimeSpan? _origin;
    private double _elapsed;
    /// <summary>Bumped on every attach and detach, so frame callbacks from an earlier attachment retire themselves.</summary>
    private int _loop;

    protected Illustration()
    {
        ActualThemeVariantChanged += (_, _) =>
        {
            _palette = null;
            _texts.Clear();
            _pens.Clear();
            InvalidateVisual();
        };
    }

    /// <summary>Size of the canvas <see cref="DrawFrame"/> draws on; it is scaled uniformly to fit the control.</summary>
    protected abstract Size DesignSize { get; }

    /// <summary>Length of one loop in seconds, including the fade at its end.</summary>
    protected abstract double CycleSeconds { get; }

    /// <summary>Draws the frame <paramref name="t"/> seconds into the current loop.</summary>
    protected abstract void DrawFrame(DrawingContext ctx, double t);

    protected Palette Colors => _palette ??= Palette.Resolve(this);

    /// <summary>Plays the story from the start, e.g. after a property it depends on changed.</summary>
    protected void Restart()
    {
        _origin = null;
        _elapsed = 0;
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var design = DesignSize;
        double scale = MaxScale;
        if (!double.IsInfinity(availableSize.Width)) scale = Math.Min(scale, availableSize.Width / design.Width);
        if (!double.IsInfinity(availableSize.Height)) scale = Math.Min(scale, availableSize.Height / design.Height);
        return new Size(design.Width * scale, design.Height * scale);
    }

    public sealed override void Render(DrawingContext context)
    {
        var design = DesignSize;
        double scale = Math.Min(Bounds.Width / design.Width, Bounds.Height / design.Height);
        if (!(scale > 0)) return;

        double cycle = CycleSeconds;
        double t = _elapsed % cycle;
        double opacity = Math.Min(Progress(t, 0, FadeIn), 1 - Progress(t, cycle - FadeOut, cycle));
        var offset = new Vector((Bounds.Width - design.Width * scale) / 2, (Bounds.Height - design.Height * scale) / 2);

        using (context.PushOpacity(opacity))
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(offset)))
            DrawFrame(context, t);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        int loop = ++_loop;
        _origin = null;

        void Tick(TimeSpan now)
        {
            if (loop != _loop) return;
            _origin ??= now;
            _elapsed = (now - _origin.Value).TotalSeconds;
            InvalidateVisual();
            top.RequestAnimationFrame(Tick);
        }
        top.RequestAnimationFrame(Tick);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _loop++;
    }

    // ---- Drawing helpers ----

    protected enum Align { Left, Center, Right }

    protected void Text(DrawingContext ctx, string text, double x, double y, double size, IBrush brush,
        FontWeight weight = FontWeight.Normal, bool mono = false, Align align = Align.Left)
    {
        var formatted = Format(text, size, brush, weight, mono);
        double left = align switch
        {
            Align.Center => x - formatted.Width / 2,
            Align.Right => x - formatted.Width,
            _ => x,
        };
        ctx.DrawText(formatted, new Point(left, y));
    }

    protected double TextWidth(string text, double size, FontWeight weight = FontWeight.Normal, bool mono = false) =>
        Format(text, size, Colors.Text, weight, mono).Width;

    /// <summary>Strokes one of the theme's 24×24 Lucide icons (e.g. "IconTrash") into a <paramref name="size"/>-unit square.</summary>
    protected void Icon(DrawingContext ctx, string key, double x, double y, double size, IBrush stroke, double thickness = 1.8)
    {
        if (Colors.Icon(key) is not { } geometry) return;
        double s = size / 24;
        using (ctx.PushTransform(Matrix.CreateScale(s, s) * Matrix.CreateTranslation(x, y)))
            ctx.DrawGeometry(null, Pen(stroke, thickness / s), geometry);
    }

    /// <summary>A small rounded label whose right edge is at <paramref name="right"/>.</summary>
    protected void Pill(DrawingContext ctx, string text, double right, double y, Tone tone)
    {
        var (background, foreground) = Colors.ToneBrushes(tone);
        double width = TextWidth(text, 11, FontWeight.Bold) + 16;
        ctx.DrawRectangle(background, null, new Rect(right - width, y, width, 20), 4, 4);
        Text(ctx, text, right - width / 2, y + 3, 11, foreground, FontWeight.Bold, align: Align.Center);
    }

    protected IPen Pen(IBrush brush, double thickness = 1, bool dashed = false)
    {
        var key = (brush, thickness, dashed);
        if (!_pens.TryGetValue(key, out var pen))
        {
            pen = new ImmutablePen((IImmutableBrush)brush, thickness,
                dashed ? new ImmutableDashStyle([3, 3], 0) : null, PenLineCap.Round, PenLineJoin.Round);
            _pens[key] = pen;
        }
        return pen;
    }

    private FormattedText Format(string text, double size, IBrush brush, FontWeight weight, bool mono)
    {
        var key = new TextKey(text, size, brush, weight, mono);
        if (_texts.TryGetValue(key, out var formatted)) return formatted;
        // Hex dumps of random bytes produce many one-off strings; start over rather than grow without bound.
        if (_texts.Count > 2048) _texts.Clear();
        var typeface = new Typeface(mono ? Colors.Mono : FontFamily.Default, FontStyle.Normal, weight);
        formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, size, brush);
        _texts[key] = formatted;
        return formatted;
    }

    // ---- Timing helpers ----

    /// <summary>0 before <paramref name="start"/>, 1 after <paramref name="end"/>, linear in between.</summary>
    protected static double Progress(double t, double start, double end) =>
        end <= start ? (t >= end ? 1 : 0) : Math.Clamp((t - start) / (end - start), 0, 1);

    protected static double EaseInOut(double p) => p < 0.5 ? 4 * p * p * p : 1 - Math.Pow(-2 * p + 2, 3) / 2;

    protected static double EaseOut(double p) => 1 - Math.Pow(1 - p, 3);

    protected static double Lerp(double from, double to, double p) => from + (to - from) * p;

    /// <summary>Stable pseudo-random bits for "random" bytes and noise, so every loop shows the same story.</summary>
    protected static uint Hash(int a, int b = 0, int c = 0)
    {
        unchecked
        {
            uint h = (uint)a * 0x9E3779B1u ^ (uint)b * 0x85EBCA77u ^ (uint)c * 0xC2B2AE3Du;
            h ^= h >> 15;
            h *= 0x2C1B3C6Du;
            h ^= h >> 12;
            h *= 0x297A2D39u;
            h ^= h >> 15;
            return h;
        }
    }

    private readonly record struct TextKey(string Text, double Size, IBrush Brush, FontWeight Weight, bool Mono);

    /// <summary>The theme's colours as immutable brushes, plus the mono font and icon geometries.</summary>
    protected sealed class Palette
    {
        private readonly Control _owner;
        private readonly Dictionary<string, Geometry?> _icons = new();

        public required IBrush Surface, Sunken, Hover, Hairline, HairlineStrong, Text, TextSecondary, TextTertiary,
            Accent, AccentSoft, Ink, OnInk, Danger, DangerSoft, Success, SuccessSoft, Warning, WarningSoft;
        /// <summary>Tertiary text at rising opacities: the texture of "random data".</summary>
        public required IReadOnlyList<IBrush> Noise;
        public required FontFamily Mono;

        private Palette(Control owner) => _owner = owner;

        public static Palette Resolve(Control owner)
        {
            var theme = owner.ActualThemeVariant;
            Color ColorOf(string key) => owner.FindResource(theme, key) is ISolidColorBrush b ? b.Color : Avalonia.Media.Colors.Gray;
            IBrush Brush(string key) => new ImmutableSolidColorBrush(ColorOf(key));

            var tertiary = ColorOf("TextTertiary");
            return new Palette(owner)
            {
                Surface = Brush("Surface"), Sunken = Brush("SurfaceSunken"), Hover = Brush("SurfaceHover"),
                Hairline = Brush("Hairline"), HairlineStrong = Brush("HairlineStrong"),
                Text = Brush("TextPrimary"), TextSecondary = Brush("TextSecondary"), TextTertiary = Brush("TextTertiary"),
                Accent = Brush("Accent"), AccentSoft = Brush("AccentSoft"), Ink = Brush("Ink"), OnInk = Brush("OnInk"),
                Danger = Brush("Danger"), DangerSoft = Brush("DangerSoft"),
                Success = Brush("Success"), SuccessSoft = Brush("SuccessSoft"),
                Warning = Brush("Warning"), WarningSoft = Brush("WarningSoft"),
                Noise = [.. Enumerable.Range(0, 6).Select(i => new ImmutableSolidColorBrush(tertiary, 0.12 + i * 0.12))],
                Mono = owner.FindResource(theme, "MonoFont") as FontFamily ?? FontFamily.Default,
            };
        }

        public (IBrush Background, IBrush Foreground) ToneBrushes(Tone tone) => tone switch
        {
            Tone.Accent => (AccentSoft, Accent),
            Tone.Success => (SuccessSoft, Success),
            Tone.Warning => (WarningSoft, Warning),
            Tone.Danger => (DangerSoft, Danger),
            _ => (Hover, TextSecondary),
        };

        public Geometry? Icon(string key)
        {
            if (!_icons.TryGetValue(key, out var geometry))
                _icons[key] = geometry = _owner.FindResource(key) as Geometry;
            return geometry;
        }
    }
}
