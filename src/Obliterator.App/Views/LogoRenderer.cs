using SkiaSharp;

namespace Obliterator.App.Views;

/// <summary>
/// The Obliterator mark: a bold "O" whose lower half is sliced into strips that drop away,
/// as if it had just gone through a shredder. Mint-to-teal gradient on a deep green-black tile.
/// One renderer feeds the in-app tile, the splash and the exported .ico/.png files.
/// </summary>
internal static class LogoRenderer
{
    public static readonly SKColor Accent = SKColor.Parse("#1FB98E");
    private static readonly SKColor[] Mint = [SKColor.Parse("#C6FFE9"), SKColor.Parse("#34E8BE"), SKColor.Parse("#0E9C7C")];
    private static readonly float[] Drop = [0.15f, 0.6f, 0.3f, 0.85f, 0.45f, 1.0f, 0.25f, 0.7f];

    /// <summary>Draws the full tile into a <paramref name="size"/>×<paramref name="size"/> square at the origin.</summary>
    public static void DrawTile(SKCanvas c, float size)
    {
        using (var tile = new SKPaint { IsAntialias = true })
        {
            tile.Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, size),
                [SKColor.Parse("#12221E"), SKColor.Parse("#07110E")], SKShaderTileMode.Clamp);
            c.DrawRoundRect(new SKRect(0, 0, size, size), size * 0.2f, size * 0.2f, tile);
        }
        DrawMark(c, size * 0.5f, size * 0.43f, size * 0.27f, size);
    }

    /// <summary>Draws just the shredded "O" centred on (<paramref name="cx"/>, <paramref name="cy"/>).</summary>
    public static void DrawMark(SKCanvas c, float cx, float cy, float outer, float scaleRef)
    {
        float inner = outer * 0.54f;
        bool small = scaleRef < 40;
        int strips = small ? 4 : 8;
        float gap = Math.Max(1f, scaleRef * 0.013f);
        float cut = cy + outer * 0.05f;

        using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
        paint.Shader = SKShader.CreateLinearGradient(new SKPoint(0, cy - outer), new SKPoint(0, cy + outer * 1.6f),
            Mint, [0f, 0.45f, 1f], SKShaderTileMode.Clamp);

        using var ring = new SKPath { FillType = SKPathFillType.EvenOdd };
        ring.AddCircle(cx, cy, outer);
        ring.AddCircle(cx, cy, inner);

        // Intact top half.
        c.Save();
        c.ClipRect(new SKRect(cx - outer - 2, cy - outer - 2, cx + outer + 2, cut));
        c.DrawPath(ring, paint);
        c.Restore();

        // Shredded bottom half: vertical strips, each dropped a little further.
        float stripW = 2 * outer / strips;
        for (int i = 0; i < strips; i++)
        {
            float x0 = cx - outer + i * stripW;
            float drop = scaleRef * (small ? 0.035f : 0.018f + 0.05f * Drop[i % Drop.Length]);
            c.Save();
            c.ClipRect(new SKRect(x0 + gap / 2, cut + gap * 0.8f, x0 + stripW - gap / 2, cut + outer * 2));
            c.Translate(0, drop);
            c.DrawPath(ring, paint);
            c.Restore();
        }
    }

    /// <summary>Renders the tile as PNG bytes (used for icon export and the Linux launcher icon).</summary>
    public static byte[] RenderPng(int size)
    {
        using var bmp = new SKBitmap(new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(SKColors.Transparent);
            DrawTile(canvas, size);
        }
        using var image = SKImage.FromBitmap(bmp);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>Writes obliterator.ico (PNG-compressed entries), obliterator-256.png and obliterator-tray.png.</summary>
    public static void ExportIcons(string dir)
    {
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "obliterator-256.png"), RenderPng(256));
        File.WriteAllBytes(Path.Combine(dir, "obliterator-tray.png"), RenderPng(64));
        int[] sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];
        var images = sizes.Select(RenderPng).ToArray();
        using var fs = File.Create(Path.Combine(dir, "obliterator.ico"));
        using var w = new BinaryWriter(fs);
        w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)sizes.Length);
        int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            byte dim = (byte)(sizes[i] >= 256 ? 0 : sizes[i]);
            w.Write(dim); w.Write(dim); w.Write((byte)0); w.Write((byte)0);
            w.Write((ushort)1); w.Write((ushort)32); w.Write(images[i].Length); w.Write(offset);
            offset += images[i].Length;
        }
        foreach (var img in images) w.Write(img);
    }
}
