using SkiaSharp;

namespace Saas.Infrastructure.Demo;

/// <summary>
/// Small generated pictures for demo data (product photos, listing photos, receipts, logos): a two-tone gradient with a short label,
/// drawn in memory. The same arguments always give the same bytes. Seeders store them under fixed keys (<c>demo/{product}/...</c>) and
/// reuse a small set, so reseeding overwrites them instead of piling up files (removal deletes rows, not stored files).
/// </summary>
public static class DemoImages
{
    private static readonly string[] Palette =
    [
        "#0f766e", "#1d4ed8", "#b45309", "#be123c", "#4d7c0f", "#6d28d9", "#0e7490", "#a16207", "#9d174d", "#15803d", "#c2410c", "#334155",
    ];

    /// <summary>A colour from a fixed palette for <paramref name="index"/> (wraps around).</summary>
    public static string Colour(int index) => Palette[((index % Palette.Length) + Palette.Length) % Palette.Length];

    /// <summary>A JPEG (or PNG when <paramref name="png"/>) of <paramref name="width"/>×<paramref name="height"/> with a gradient and up to two lines of text.</summary>
    public static byte[] Picture(int width, int height, string colour, string label, string? subLabel = null, bool png = false)
    {
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        var canvas = surface.Canvas;
        var top = SKColor.Parse(colour);
        top.ToHsl(out var h, out var s, out var l);
        var bottom = SKColor.FromHsl(h, s, Math.Max(5, l - 18));
        using (var paint = new SKPaint())
        {
            paint.Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(width, height), [top, bottom], SKShaderTileMode.Clamp);
            canvas.DrawRect(0, 0, width, height, paint);
        }
        using (var stripe = new SKPaint { Color = new SKColor(255, 255, 255, 28), IsAntialias = true })
            canvas.DrawCircle(width * 0.82f, height * 0.18f, Math.Min(width, height) * 0.35f, stripe);
        using var typeface = SKTypeface.FromFamilyName(null, SKFontStyle.Bold);
        using var text = new SKPaint { Color = SKColors.White, IsAntialias = true };
        var size = Math.Max(10f, Math.Min(width / Math.Max(6f, label.Length * 0.62f), height / 5f));
        using (var font = new SKFont(typeface, size))
            canvas.DrawText(label, width / 2f, height / 2f + size * 0.35f, SKTextAlign.Center, font, text);
        if (!string.IsNullOrWhiteSpace(subLabel))
        {
            using var small = new SKFont(SKTypeface.FromFamilyName(null), size * 0.5f);
            using var soft = new SKPaint { Color = new SKColor(255, 255, 255, 210), IsAntialias = true };
            canvas.DrawText(subLabel, width / 2f, height / 2f + size * 1.25f, SKTextAlign.Center, small, soft);
        }
        using var image = surface.Snapshot();
        using var data = png ? image.Encode(SKEncodedImageFormat.Png, 100) : image.Encode(SKEncodedImageFormat.Jpeg, 80);
        return data.ToArray();
    }

    /// <summary>A transparent PNG with dark "ink" text only, for a signature or a stamp placeholder.</summary>
    public static byte[] Ink(int width, int height, string text, string colour = "#1e3a8a", bool ring = false)
    {
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        using var ink = new SKPaint { Color = SKColor.Parse(colour), IsAntialias = true, StrokeWidth = Math.Max(2, height / 40f) };
        if (ring)
        {
            ink.Style = SKPaintStyle.Stroke;
            var r = Math.Min(width, height) / 2f - ink.StrokeWidth * 2;
            canvas.DrawCircle(width / 2f, height / 2f, r, ink);
            canvas.DrawCircle(width / 2f, height / 2f, r * 0.8f, ink);
            ink.Style = SKPaintStyle.Fill;
        }
        using var typeface = SKTypeface.FromFamilyName(null, ring ? SKFontStyle.Bold : SKFontStyle.Italic);
        var size = Math.Max(10f, Math.Min(width / Math.Max(6f, text.Length * 0.6f), height / (ring ? 6f : 2.6f)));
        using var font = new SKFont(typeface, size);
        canvas.DrawText(text, width / 2f, height / 2f + size * 0.35f, SKTextAlign.Center, font, ink);
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
