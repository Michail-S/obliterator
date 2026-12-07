using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace Obliterator.App.Views;

/// <summary>The app tile (see <see cref="LogoRenderer"/>), rasterised at the exact device size so it stays crisp.</summary>
public sealed class AppTile : Control
{
    private WriteableBitmap? _bitmap;
    private PixelSize _rendered;

    public override void Render(DrawingContext ctx)
    {
        double s = Math.Min(Bounds.Width, Bounds.Height);
        if (s <= 0) return;
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        int px = Math.Max(1, (int)Math.Round(s * scale));
        if (_bitmap is null || _rendered.Width != px)
        {
            _bitmap?.Dispose();
            _bitmap = new WriteableBitmap(new PixelSize(px, px), new Vector(96 * scale, 96 * scale), PixelFormat.Bgra8888, AlphaFormat.Premul);
            using (var fb = _bitmap.Lock())
            using (var surface = SKSurface.Create(new SKImageInfo(px, px, SKColorType.Bgra8888, SKAlphaType.Premul), fb.Address, fb.RowBytes))
            {
                surface.Canvas.Clear(SKColors.Transparent);
                LogoRenderer.DrawTile(surface.Canvas, px);
                surface.Canvas.Flush();
            }
            _rendered = new PixelSize(px, px);
        }
        ctx.DrawImage(_bitmap, new Rect(0, 0, s, s));
    }
}
