using QRCoder;
using SkiaSharp;
using SonoCode.Core.Audio;
using ZXing;
using ZXing.Common;

namespace SonoCode.Core.Imaging;

/// <summary>
/// Renders and decodes standard ISO QR codes carrying Opus-compressed audio in Base45 Alphanumeric mode.
/// - Compatible with Google ML Kit live scanning (~50 ms lock from PC screens, paper, or skin)
/// - Rendered with smooth tattoo-friendly rounded modules & modern finders on high-contrast white
/// </summary>
public static class QrOpusCodec
{
    public const string QrPrefix = "SC1:";     // Opus (Concentus) Base45
    public const string SnacQrPrefix = "SC2:"; // SNAC 24kHz Neural Audio Codec Base45

    /// <summary>
    /// Encodes Opus binary bytes into a Base45 Alphanumeric QR string ("SC1:...").
    /// </summary>
    public static string EncodeToQrText(byte[] opusBytes)
    {
        ArgumentNullException.ThrowIfNull(opusBytes);
        return QrPrefix + Base45Codec.Encode(opusBytes);
    }

    /// <summary>
    /// Encodes SNAC 24kHz neural token bytes into a compact Base45 Alphanumeric QR string ("SC2:...").
    /// </summary>
    public static string EncodeSnacToQrText(byte[] snacBytes)
    {
        ArgumentNullException.ThrowIfNull(snacBytes);
        return SnacQrPrefix + Base45Codec.Encode(snacBytes);
    }

    public static bool TryExtractSnacBytes(string qrText, out byte[]? snacBytes)
    {
        snacBytes = null;
        if (string.IsNullOrWhiteSpace(qrText)) return false;
        var trimmed = qrText.Trim();
        if (!trimmed.StartsWith(SnacQrPrefix, StringComparison.Ordinal)) return false;
        return Base45Codec.TryDecode(trimmed[SnacQrPrefix.Length..], out snacBytes) && snacBytes is not null;
    }

    /// <summary>
    /// Decodes a scanned QR string ("SC1:...") directly back into playable Opus WAV bytes.
    /// </summary>
    public static bool TryDecodeQrText(string qrText, out byte[]? wavBytes, out int durationMs)
    {
        wavBytes = null;
        durationMs = 0;

        if (string.IsNullOrWhiteSpace(qrText))
            return false;

        var trimmed = qrText.Trim();
        if (!trimmed.StartsWith(QrPrefix, StringComparison.Ordinal))
            return false;

        var b45 = trimmed[QrPrefix.Length..];
        if (!Base45Codec.TryDecode(b45, out var opusBytes) || opusBytes is null)
            return false;

        return OpusAudioCodec.TryDecodeToWav(opusBytes, out wavBytes, out durationMs);
    }

    /// <summary>
    /// Decodes a standard ISO QR code carrying an Opus payload from a static image/screenshot
    /// using ZXing.Net (for Gallery / Upload PNG flows and tests).
    /// </summary>
    public static bool TryDecodeBitmap(SKBitmap bitmap, out byte[]? wavBytes, out int durationMs)
    {
        wavBytes = null;
        durationMs = 0;

        if (bitmap is null || bitmap.Width < 100 || bitmap.Height < 100)
            return false;

        int w = bitmap.Width;
        int h = bitmap.Height;
        var pixels = bitmap.Pixels;
        var rgb = new byte[w * h * 3];
        for (int i = 0; i < pixels.Length; i++)
        {
            var c = pixels[i];
            int o = i * 3;
            rgb[o] = c.Red;
            rgb[o + 1] = c.Green;
            rgb[o + 2] = c.Blue;
        }

        var reader = new BarcodeReaderGeneric
        {
            AutoRotate = true,
            Options = new DecodingOptions
            {
                TryHarder = true,
                TryInverted = true,
                PossibleFormats = [BarcodeFormat.QR_CODE]
            }
        };

        var source = new RGBLuminanceSource(rgb, w, h, RGBLuminanceSource.BitmapFormat.RGB24);
        var result = reader.Decode(source);
        if (result is null || string.IsNullOrEmpty(result.Text))
            return false;

        return TryDecodeQrText(result.Text, out wavBytes, out durationMs);
    }

    public static bool TryReadRawQrText(SKBitmap bitmap, out string? qrText)
    {
        qrText = null;
        if (bitmap is null || bitmap.Width < 100 || bitmap.Height < 100)
            return false;

        int w = bitmap.Width;
        int h = bitmap.Height;
        var pixels = bitmap.Pixels;
        var rgb = new byte[w * h * 3];
        for (int i = 0; i < pixels.Length; i++)
        {
            var c = pixels[i];
            int o = i * 3;
            rgb[o] = c.Red;
            rgb[o + 1] = c.Green;
            rgb[o + 2] = c.Blue;
        }

        var reader = new BarcodeReaderGeneric
        {
            AutoRotate = true,
            Options = new DecodingOptions
            {
                TryHarder = true,
                TryInverted = true,
                PossibleFormats = [BarcodeFormat.QR_CODE]
            }
        };

        var source = new RGBLuminanceSource(rgb, w, h, RGBLuminanceSource.BitmapFormat.RGB24);
        var result = reader.Decode(source);
        if (result is null || string.IsNullOrEmpty(result.Text))
            return false;

        qrText = result.Text;
        return true;
    }

    /// <summary>
    /// Draws a tiny, ultra-clean 29x29 ECC-H (30% damage tolerance) ISO QR code for Cloud Vault ("SC3:...")
    /// with large, smooth rounded capsules — ideal for tattooing and instant ~30 ms ML Kit scanning.
    /// </summary>
    public static void DrawRawQrText(SKCanvas canvas, string qrText, SKRect targetRect, QRCodeGenerator.ECCLevel eccLevel = QRCodeGenerator.ECCLevel.H)
    {
        using var generator = new QRCodeGenerator();
        using var qrData = generator.CreateQrCode(qrText, eccLevel);
        DrawQrData(canvas, qrData, targetRect);
    }

    /// <summary>
    /// Draws a standard ISO QR code carrying either a SNAC 24kHz neural payload ("SC2:...")
    /// or an Opus payload ("SC1:...") using smooth, tattoo-friendly rounded capsules.
    /// </summary>
    public static void DrawQrRegion(SKCanvas canvas, byte[] payloadBytes, SKRect targetRect, bool isSnacNeural = false)
    {
        string qrText = isSnacNeural ? EncodeSnacToQrText(payloadBytes) : EncodeToQrText(payloadBytes);

        // Use ECC Level M for shorter clips (more damage tolerance for skin/tattoos),
        // and ECC Level L for longer clips to keep the QR grid as simple as possible.
        var eccLevel = qrText.Length <= 2200 ? QRCodeGenerator.ECCLevel.M : QRCodeGenerator.ECCLevel.L;

        using var generator = new QRCodeGenerator();
        using var qrData = generator.CreateQrCode(qrText, eccLevel);
        DrawQrData(canvas, qrData, targetRect);
    }

    private static void DrawQrData(SKCanvas canvas, QRCodeData qrData, SKRect targetRect)
    {

        var matrix = qrData.ModuleMatrix;
        int totalSize = matrix.Count;
        // QRCoder includes a 4-module quiet zone on each side; strip 2 so we control our own clean quiet zone
        int offset = 4;
        int n = totalSize - 8;
        if (n <= 0)
        {
            offset = 0;
            n = totalSize;
        }

        float cellSize = targetRect.Width / n;
        var inkColor = new SKColor(0x0A, 0x0A, 0x0A);
        var bgColor = SKColors.White;

        // 1) Draw the 3 standard ISO QR finder patterns with sleek rounded corners (exact 1:1:3:1:1 cross)
        DrawRoundedFinder(canvas, targetRect.Left, targetRect.Top, cellSize, inkColor, bgColor);
        DrawRoundedFinder(canvas, targetRect.Left + (n - 7) * cellSize, targetRect.Top, cellSize, inkColor, bgColor);
        DrawRoundedFinder(canvas, targetRect.Left, targetRect.Top + (n - 7) * cellSize, cellSize, inkColor, bgColor);

        // 2) Draw data & alignment modules as smooth rounded dots/capsules (preserves strong contrast under blur)
        using var dotPaint = new SKPaint { Color = inkColor, IsAntialias = true };
        float pad = cellSize * 0.015f;
        float radius = (cellSize - pad * 2f) * 0.30f;

        for (int y = 0; y < n; y++)
        {
            int x = 0;
            while (x < n)
            {
                if (IsFinderModule(x, y, n) || !matrix[y + offset][x + offset])
                {
                    x++;
                    continue;
                }

                int runStart = x;
                while (x < n && !IsFinderModule(x, y, n) && matrix[y + offset][x + offset])
                    x++;

                float left = targetRect.Left + runStart * cellSize + pad;
                float right = targetRect.Left + x * cellSize - pad;
                float top = targetRect.Top + y * cellSize + pad;
                float bottom = targetRect.Top + (y + 1) * cellSize - pad;
                canvas.DrawRoundRect(new SKRect(left, top, right, bottom), radius, radius, dotPaint);
            }
        }
    }

    private static bool IsFinderModule(int x, int y, int n)
    {
        return (x < 7 && y < 7)
            || (x >= n - 7 && y < 7)
            || (x < 7 && y >= n - 7);
    }

    private static void DrawRoundedFinder(SKCanvas canvas, float left, float top, float cellSize, SKColor inkColor, SKColor bgColor)
    {
        using var ink = new SKPaint { Color = inkColor, IsAntialias = true };
        using var bg = new SKPaint { Color = bgColor, IsAntialias = true };

        canvas.DrawRoundRect(new SKRect(left, top, left + cellSize * 7f, top + cellSize * 7f), cellSize * 0.9f, cellSize * 0.9f, ink);
        canvas.DrawRoundRect(new SKRect(left + cellSize, top + cellSize, left + cellSize * 6f, top + cellSize * 6f), cellSize * 0.55f, cellSize * 0.55f, bg);
        canvas.DrawRoundRect(new SKRect(left + cellSize * 2f, top + cellSize * 2f, left + cellSize * 5f, top + cellSize * 5f), cellSize * 0.45f, cellSize * 0.45f, ink);
    }
}
