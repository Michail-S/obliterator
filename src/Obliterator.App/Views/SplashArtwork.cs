using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace Obliterator.App.Views;

/// <summary>
/// Generative splash background ("Passes"): families of wavy lines, one per overwrite pass, with a
/// diagonal band wiped clean through them. Drawn with fixed seeds, so it is identical on every
/// launch, straight into a bitmap on a worker thread.
/// </summary>
internal static class SplashArtwork
{
    public const string Title = "Passes";

    /// <summary>Text panel colour at the top and bottom; the panel fades into the artwork.</summary>
    public static readonly SKColor PanelTop = SKColor.Parse("#EFF0E2");
    public static readonly SKColor PanelBottom = SKColor.Parse("#E8EAD8");

    /// <summary>Where the artwork starts; the text panel fades into it over the next ~200 px.</summary>
    private const float ArtLeft = 250;

    private static readonly SKColor Paper = SKColor.Parse("#ECEEDF");

    public static WriteableBitmap Render(double width, double height, double scale)
    {
        int pw = Math.Max(1, (int)Math.Round(width * scale));
        int ph = Math.Max(1, (int)Math.Round(height * scale));
        var bitmap = new WriteableBitmap(new PixelSize(pw, ph), new Vector(96 * scale, 96 * scale), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var fb = bitmap.Lock())
        {
            using var surface = SKSurface.Create(new SKImageInfo(pw, ph, SKColorType.Bgra8888, SKAlphaType.Premul), fb.Address, fb.RowBytes);
            var canvas = surface.Canvas;
            canvas.Scale((float)scale);
            Compose(canvas, (float)width, (float)height);
            canvas.Flush();
        }
        return bitmap;
    }

    /// <summary>
    /// The whole splash background: artwork on the right and a panel in the artwork's own tone that
    /// blends into it without a hard edge, with one paper grain across both.
    /// </summary>
    private static void Compose(SKCanvas c, float w, float h)
    {
        c.Save();
        c.Translate(ArtLeft, 0);
        c.ClipRect(new SKRect(0, 0, w - ArtLeft, h));
        PaintPasses(c, w - ArtLeft, h);
        c.Restore();

        // Panel colour, masked by a smoothstep fade so there is no visible band. It stays fully
        // opaque a little past the artwork's clip line, so that edge never shows.
        float start = ArtLeft + 12, end = ArtLeft + 230;
        const int stops = 9;
        var alphas = new SKColor[stops + 1];
        var positions = new float[stops + 1];
        alphas[0] = SKColors.Black;
        positions[0] = 0;
        for (int i = 0; i < stops; i++)
        {
            float t = i / (float)(stops - 1);
            float eased = t * t * (3 - 2 * t);
            alphas[i + 1] = SKColors.Black.WithAlpha((byte)(255 * (1 - eased)));
            positions[i + 1] = (start + t * (end - start)) / end;
        }
        c.SaveLayer(null);
        using (var tone = new SKPaint())
        {
            tone.Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, h), [PanelTop, PanelBottom], SKShaderTileMode.Clamp);
            c.DrawRect(0, 0, w, h, tone);
        }
        using (var mask = new SKPaint { BlendMode = SKBlendMode.DstIn })
        {
            mask.Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(end, 0), alphas, positions, SKShaderTileMode.Clamp);
            c.DrawRect(0, 0, w, h, mask);
        }
        c.Restore();

        Grain(c, w, h, new Random(7), 2, 9);
    }

    private static void PaintPasses(SKCanvas c, float w, float h)
    {
        var rnd = new Random(35);
        c.DrawColor(Paper);
        Glow(c, w * 0.35f, h * 0.30f, w * 0.9f, SKColors.White, 0.35f, SKBlendMode.SrcOver);
        Glow(c, w * 0.85f, h * 0.15f, w * 0.7f, SKColor.Parse("#7CF2D3"), 0.16f, SKBlendMode.Multiply);

        (SKColor color, float baseY, float amp, float freq, float phase, float tilt, int lines)[] passes =
        [
            (SKColor.Parse("#F4B23A"), 0.66f, 46, 0.016f, 4.0f, 0.15f, 22),
            (SKColor.Parse("#FF5A36"), 0.08f, 52, 0.012f, 0.4f, 0.30f, 26),
            (SKColor.Parse("#0E7C63"), 0.36f, 72, 0.009f, 2.1f, -0.32f, 28),
        ];
        using var stroke = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2.3f, StrokeCap = SKStrokeCap.Round };
        foreach (var pass in passes)
        {
            stroke.Color = pass.color.WithAlpha(235);
            for (int j = 0; j < pass.lines; j++)
            {
                using var path = new SKPath();
                bool first = true;
                for (float x = -20; x <= w + 20; x += 4)
                {
                    float y = h * pass.baseY + j * 5.6f + pass.amp * (1 + 0.006f * j) * MathF.Sin(x * pass.freq + pass.phase + j * 0.055f) + pass.tilt * x;
                    if (first) { path.MoveTo(x, y); first = false; } else path.LineTo(x, y);
                }
                c.DrawPath(path, stroke);
            }
        }

        // The erased band: one pass wiping cleanly through everything, leaving a few specks.
        c.Save();
        c.RotateDegrees(18, w * 0.62f, h * 0.5f);
        var band = new SKRect(w * 0.54f, -h * 0.3f, w * 0.54f + 64, h * 1.3f);
        using (var erase = new SKPaint { IsAntialias = true, Color = Paper })
            c.DrawRect(band, erase);
        using (var edge = new SKPaint { IsAntialias = true, Color = SKColor.Parse("#1D1A17"), StrokeWidth = 1.4f })
        {
            c.DrawLine(band.Left, band.Top, band.Left, band.Bottom, edge);
            c.DrawLine(band.Right, band.Top, band.Right, band.Bottom, edge);
        }
        using (var speck = new SKPaint { IsAntialias = true })
        {
            for (int i = 0; i < 90; i++)
            {
                float x = band.Left + 4 + (float)rnd.NextDouble() * (band.Width - 8);
                float y = band.Top + (float)rnd.NextDouble() * band.Height;
                speck.Color = passes[rnd.Next(passes.Length)].color.WithAlpha((byte)rnd.Next(60, 200));
                c.DrawCircle(x, y, 0.6f + (float)rnd.NextDouble() * 1.4f, speck);
            }
        }
        c.Restore();
        Grain(c, w, h, rnd, 4, 12);
    }

    private static void Glow(SKCanvas c, float x, float y, float r, SKColor color, float strength, SKBlendMode mode)
    {
        using var p = new SKPaint { IsAntialias = true, BlendMode = mode };
        p.Shader = SKShader.CreateRadialGradient(new SKPoint(x, y), r,
            [color.WithAlpha((byte)(255 * strength)), color.WithAlpha((byte)(255 * strength * 0.35f)), color.WithAlpha(0)],
            [0f, 0.45f, 1f], SKShaderTileMode.Clamp);
        c.DrawCircle(x, y, r, p);
    }

    /// <summary>Faint dark one-pixel specks that give the background a paper-like grain.</summary>
    private static void Grain(SKCanvas c, float w, float h, Random rnd, int minAlpha, int maxAlpha)
    {
        using var g = new SKPaint();
        int count = (int)(w * h / 55);
        for (int i = 0; i < count; i++)
        {
            g.Color = SKColors.Black.WithAlpha((byte)rnd.Next(minAlpha, maxAlpha));
            c.DrawRect((float)rnd.NextDouble() * w, (float)rnd.NextDouble() * h, 1, 1, g);
        }
    }
}
