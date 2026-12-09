using SkiaSharp;

namespace PropertySite.Api.Sync;

/// <summary>Resizes and re-encodes images with SkiaSharp (MIT licence). Returns null when the bytes cannot or should not be decoded (svg, animated gif, unknown format).</summary>
public static class ImageVariants
{
    public record Result(byte[] Large, byte[]? Thumb, int Width, int Height);

    public static Result? Encode(byte[] bytes, int thumbPx, int largePx, string ext, int quality)
    {
        if (bytes.Length > 3 && bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46) return null; // gif: may be animated
        try
        {
            using var data = SKData.CreateCopy(bytes);
            using var codec = SKCodec.Create(data);
            if (codec == null) return null;
            using var decoded = SKBitmap.Decode(codec);
            if (decoded == null) return null;
            using var src = Orient(decoded, codec.EncodedOrigin);

            var format = ext == ".webp" ? SKEncodedImageFormat.Webp : SKEncodedImageFormat.Jpeg;
            var large = Scale(src, largePx);
            var largeBytes = Save(large, format, quality);
            var w = large.Width; var h = large.Height;
            if (!ReferenceEquals(large, src)) large.Dispose();

            byte[]? thumbBytes = null;
            if (Math.Max(src.Width, src.Height) > thumbPx)
            {
                var thumb = Scale(src, thumbPx);
                thumbBytes = Save(thumb, format, Math.Max(60, quality - 5));
                if (!ReferenceEquals(thumb, src)) thumb.Dispose();
            }
            return new Result(largeBytes, thumbBytes, w, h);
        }
        catch (Exception) { return null; }
    }

    private static SKBitmap Scale(SKBitmap src, int maxEdge)
    {
        var longest = Math.Max(src.Width, src.Height);
        if (longest <= maxEdge) return src;
        var f = maxEdge / (double)longest;
        var info = new SKImageInfo(Math.Max(1, (int)Math.Round(src.Width * f)), Math.Max(1, (int)Math.Round(src.Height * f)));
        return src.Resize(info, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)) ?? src;
    }

    private static byte[] Save(SKBitmap bmp, SKEncodedImageFormat format, int quality)
    {
        // flatten transparency onto white: jpg has no alpha
        using var flat = new SKBitmap(bmp.Width, bmp.Height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using (var c = new SKCanvas(flat)) { c.Clear(SKColors.White); c.DrawBitmap(bmp, 0, 0); }
        using var img = SKImage.FromBitmap(flat);
        using var enc = img.Encode(format, quality);
        return enc.ToArray();
    }

    private static SKBitmap Orient(SKBitmap b, SKEncodedOrigin origin)
    {
        var deg = origin switch { SKEncodedOrigin.BottomRight => 180, SKEncodedOrigin.RightTop => 90, SKEncodedOrigin.LeftBottom => 270, _ => 0 };
        if (deg == 0) return b.Copy();
        var swap = deg != 180;
        var r = new SKBitmap(swap ? b.Height : b.Width, swap ? b.Width : b.Height);
        using var c = new SKCanvas(r);
        c.Translate(r.Width / 2f, r.Height / 2f);
        c.RotateDegrees(deg);
        c.Translate(-b.Width / 2f, -b.Height / 2f);
        c.DrawBitmap(b, 0, 0);
        return r;
    }
}
