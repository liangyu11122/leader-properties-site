using SkiaSharp;

namespace PropertySite.Api.Sync;

/// <summary>Resizes and re-encodes images with SkiaSharp (MIT licence). Returns null when the bytes cannot or should not be decoded (svg, animated gif, unknown format).</summary>
public static class ImageVariants
{
    public record Result(byte[] Large, byte[]? Thumb, int Width, int Height);

    private static SKBitmap Decode(SKCodec codec, int targetLongEdge)
    {
        // JPEG (and WebP) can be decoded at 1/2, 1/4 or 1/8 size straight from the DCT: a 24-megapixel photo then needs ~6 MB instead of ~96 MB.
        // Only a scale whose result still has at least targetLongEdge pixels is used, so quality is unaffected.
        foreach (var scale in new[] { 0.125f, 0.25f, 0.5f })
        {
            var size = codec.GetScaledDimensions(scale);
            if (size.Width <= 0 || size.Height <= 0 || size.Width >= codec.Info.Width || Math.Max(size.Width, size.Height) < targetLongEdge) continue;
            var bmp = SKBitmap.Decode(codec, codec.Info.WithSize(size.Width, size.Height));
            if (bmp != null) return bmp;
        }
        return SKBitmap.Decode(codec);
    }

    public static Result? Encode(byte[] bytes, int thumbPx, int largePx, string ext, int quality)
    {
        if (bytes.Length > 3 && bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46) return null; // gif: may be animated
        try
        {
            using var data = SKData.CreateCopy(bytes);
            using var codec = SKCodec.Create(data);
            if (codec == null) return null;
            using var decoded = Decode(codec, largePx);
            if (decoded == null) return null;
            var oriented = Orient(decoded, codec.EncodedOrigin);
            try
            {
                var src = oriented;
                var format = ext == ".webp" ? SKEncodedImageFormat.Webp : SKEncodedImageFormat.Jpeg;
                var large = Scale(src, largePx);
                var largeBytes = Save(large, format, quality);
                var w = large.Width; var h = large.Height;

                byte[]? thumbBytes = null;
                if (Math.Max(src.Width, src.Height) > thumbPx)
                {
                    var thumb = Scale(large, thumbPx);
                    thumbBytes = Save(thumb, format, Math.Max(60, quality - 5));
                    if (!ReferenceEquals(thumb, large)) thumb.Dispose();
                }
                if (!ReferenceEquals(large, src)) large.Dispose();
                return new Result(largeBytes, thumbBytes, w, h);
            }
            finally { if (!ReferenceEquals(oriented, decoded)) oriented.Dispose(); }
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
        if (deg == 0) return b;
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
