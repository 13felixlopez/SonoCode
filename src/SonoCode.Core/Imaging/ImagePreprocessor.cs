using SkiaSharp;

namespace SonoCode.Core.Imaging;

/// <summary>
/// Prepares camera photos and screenshots for visual decoding:
/// applies EXIF orientation (critical for Android camera captures) and
/// downscales oversized images with area/mipmap filtering to remove PC screen moiré.
/// </summary>
public static class ImagePreprocessor
{
    public const int MaxScanDimension = 1600;

    public static SKBitmap? DecodeOrientedAndScaled(byte[] imageBytes, int maxDimension = MaxScanDimension)
    {
        if (imageBytes is null || imageBytes.Length == 0)
            return null;

        SKEncodedOrigin origin = SKEncodedOrigin.TopLeft;
        try
        {
            using var ms = new SKMemoryStream(imageBytes);
            using var codec = SKCodec.Create(ms);
            if (codec is not null)
                origin = codec.EncodedOrigin;
        }
        catch
        {
            // Fallback to default orientation if codec metadata cannot be read
        }

        var decoded = SKBitmap.Decode(imageBytes);
        if (decoded is null)
            return null;

        var oriented = ApplyExifOrigin(decoded, origin);
        if (!ReferenceEquals(oriented, decoded))
            decoded.Dispose();

        int maxSide = Math.Max(oriented.Width, oriented.Height);
        if (maxSide <= maxDimension)
            return oriented;

        float scale = (float)maxDimension / maxSide;
        int newW = Math.Max(1, (int)Math.Round(oriented.Width * scale));
        int newH = Math.Max(1, (int)Math.Round(oriented.Height * scale));

        var resized = oriented.Resize(
            new SKImageInfo(newW, newH, SKColorType.Rgba8888, SKAlphaType.Premul),
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));

        if (resized is not null)
        {
            oriented.Dispose();
            return resized;
        }

        return oriented;
    }

    private static SKBitmap ApplyExifOrigin(SKBitmap bitmap, SKEncodedOrigin origin)
    {
        if (origin == SKEncodedOrigin.TopLeft || origin == SKEncodedOrigin.Default)
            return bitmap;

        bool swapDims = origin is SKEncodedOrigin.LeftTop
            or SKEncodedOrigin.RightTop
            or SKEncodedOrigin.RightBottom
            or SKEncodedOrigin.LeftBottom;

        int dstW = swapDims ? bitmap.Height : bitmap.Width;
        int dstH = swapDims ? bitmap.Width : bitmap.Height;

        var result = new SKBitmap(dstW, dstH, bitmap.ColorType, bitmap.AlphaType);
        using var canvas = new SKCanvas(result);

        switch (origin)
        {
            case SKEncodedOrigin.TopRight:
                canvas.Scale(-1, 1);
                canvas.Translate(-dstW, 0);
                break;
            case SKEncodedOrigin.BottomRight:
                canvas.RotateDegrees(180);
                canvas.Translate(-dstW, -dstH);
                break;
            case SKEncodedOrigin.BottomLeft:
                canvas.Scale(1, -1);
                canvas.Translate(0, -dstH);
                break;
            case SKEncodedOrigin.LeftTop:
                canvas.RotateDegrees(90);
                canvas.Scale(1, -1);
                break;
            case SKEncodedOrigin.RightTop:
                canvas.Translate(dstW, 0);
                canvas.RotateDegrees(90);
                break;
            case SKEncodedOrigin.RightBottom:
                canvas.Translate(dstW, dstH);
                canvas.RotateDegrees(270);
                canvas.Scale(1, -1);
                break;
            case SKEncodedOrigin.LeftBottom:
                canvas.Translate(0, dstH);
                canvas.RotateDegrees(270);
                break;
        }

        canvas.DrawBitmap(bitmap, 0, 0);
        canvas.Flush();
        return result;
    }
}
