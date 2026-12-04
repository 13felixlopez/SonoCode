using SkiaSharp;
using SonoCode.Core.Models;

namespace SonoCode.Core.Imaging;

public static class CardRenderer
{
    public static byte[] RenderCardPng(
        SpectralData spectralData,
        string title,
        CardTheme theme = CardTheme.Midnight,
        byte[]? logoPngBytes = null)
    {
        ArgumentNullException.ThrowIfNull(spectralData);

        var palette = GetPalette(theme);
        var cleanTitle = string.IsNullOrWhiteSpace(title) ? "Audio SonoCode" : title.Trim();
        if (cleanTitle.Length > 40)
            cleanTitle = cleanTitle[..39] + "…";

        using var surface = SKSurface.Create(new SKImageInfo(SonoCodeConstants.CardWidth, SonoCodeConstants.CardHeight, SKColorType.Rgba8888, SKAlphaType.Premul));
        var canvas = surface.Canvas;

        if (theme == CardTheme.TattooStencil)
        {
            RenderTattooStencil(canvas, spectralData, cleanTitle);
            using var tattooImg = surface.Snapshot();
            using var tattooPng = tattooImg.Encode(SKEncodedImageFormat.Png, 100);
            return tattooPng.ToArray();
        }

        // Background gradient
        using (var bgPaint = new SKPaint { IsAntialias = true })
        {
            bgPaint.Shader = SKShader.CreateLinearGradient(
                new SKPoint(0, 0),
                new SKPoint(SonoCodeConstants.CardWidth, SonoCodeConstants.CardHeight),
                [palette.BgTop, palette.BgBottom],
                SKShaderTileMode.Clamp);
            canvas.DrawRect(0, 0, SonoCodeConstants.CardWidth, SonoCodeConstants.CardHeight, bgPaint);
        }

        // Subtle outer border frame
        using (var framePaint = new SKPaint
        {
            Color = palette.SubtleBorder,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 3f,
            IsAntialias = true
        })
        {
            canvas.DrawRoundRect(new SKRect(36, 36, SonoCodeConstants.CardWidth - 36, SonoCodeConstants.CardHeight - 36), 36f, 36f, framePaint);
        }

        // Header: Logo + Brand + Title + Duration pill
        DrawHeader(canvas, cleanTitle, spectralData.DurationMs, palette, logoPngBytes);

        // Center: Aesthetic Waveform (96 rounded bars)
        DrawWaveform(canvas, spectralData.WaveformBars, palette);

        // Label above spectral scanner band
        using (var labelFont = new SKFont(SKTypeface.Default, 24f))
        using (var labelPaint = new SKPaint { Color = palette.TextMuted, IsAntialias = true })
        {
            canvas.DrawText("BANDA ESPECTRAL ESCANEABLE  •  100% OFFLINE", 96f, 908f, labelFont, labelPaint);
        }

        // Bottom: Spectral Scanner Band with 4 Fiducials
        SpectralBandCodec.DrawSpectralRegion(canvas, spectralData);

        // Footer
        using (var footerFont = new SKFont(SKTypeface.Default, 22f))
        using (var footerPaint = new SKPaint { Color = palette.TextMuted, IsAntialias = true })
        {
            canvas.DrawText("SONOCODE  •  ESCANEA O SUBE ESTA IMAGEN PARA REPRODUCIR", 96f, 1430f, footerFont, footerPaint);
        }

        using var image = surface.Snapshot();
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    private static void RenderTattooStencil(SKCanvas canvas, SpectralData spectralData, string title)
    {
        // Pure white clean canvas — ready for tattoo stencil transfer
        canvas.Clear(SKColors.White);

        var inkColor = new SKColor(0x0A, 0x0A, 0x0A);

        // Minimal fine-line top title + duration (no heavy boxes or clutter)
        var ts = TimeSpan.FromMilliseconds(spectralData.DurationMs);
        string durationText = $"{(int)ts.TotalMinutes:00}:{ts.Seconds:00}";

        using (var titleFont = new SKFont(SKTypeface.FromFamilyName(null, SKFontStyle.Normal), 36f))
        using (var durFont = new SKFont(SKTypeface.FromFamilyName(null, SKFontStyle.Normal), 26f))
        using (var inkPaint = new SKPaint { Color = inkColor, IsAntialias = true })
        using (var fineLine = new SKPaint { Color = inkColor, StrokeWidth = 2f, IsAntialias = true })
        {
            canvas.DrawText(title, 96f, 210f, titleFont, inkPaint);
            canvas.DrawText(durationText, SonoCodeConstants.CardWidth - 96f, 210f, SKTextAlign.Right, durFont, inkPaint);
            canvas.DrawLine(96f, 238f, SonoCodeConstants.CardWidth - 96f, 238f, fineLine);
        }

        // Hero Fine-Line Tattoo Soundwave (96 crisp black vertical lines, pure ink on white)
        float innerLeft = 96f;
        float innerWidth = SonoCodeConstants.CardWidth - 192f;
        float centerY = 565f;
        float maxHalfHeight = 250f;
        var bars = spectralData.WaveformBars;
        int count = bars.Length > 0 ? bars.Length : SonoCodeConstants.WaveformBars;
        float slot = innerWidth / count;
        float barWidth = Math.Max(3.5f, slot * 0.48f);

        using (var axisPaint = new SKPaint { Color = inkColor, StrokeWidth = 2.2f, IsAntialias = true })
        using (var barPaint = new SKPaint { Color = inkColor, IsAntialias = true })
        {
            canvas.DrawLine(innerLeft, centerY, innerLeft + innerWidth, centerY, axisPaint);

            for (int i = 0; i < count; i++)
            {
                float amp = i < bars.Length ? Math.Clamp(bars[i], 0.05f, 1f) : 0.1f;
                float halfH = Math.Max(8f, amp * maxHalfHeight);
                float x = innerLeft + i * slot + (slot - barWidth) / 2f;
                var rect = new SKRect(x, centerY - halfH, x + barWidth, centerY + halfH);
                canvas.DrawRoundRect(rect, barWidth / 2f, barWidth / 2f, barPaint);
            }
        }

        // Scannable Tattooable Spectral Band (pure black ink on white, inverted polarity)
        SpectralBandCodec.DrawSpectralRegion(canvas, spectralData, inkOnLight: true);
    }

    private static void DrawHeader(SKCanvas canvas, string title, int durationMs, ThemePalette palette, byte[]? logoPngBytes)
    {
        float left = 90f;
        float top = 84f;

        // Logo badge (76x76)
        var logoRect = new SKRect(left, top, left + 76f, top + 76f);
        if (logoPngBytes is { Length: > 0 })
        {
            using var logoBmp = SKBitmap.Decode(logoPngBytes);
            if (logoBmp is not null)
            {
                canvas.Save();
                using var clipPath = new SKPath();
                clipPath.AddRoundRect(logoRect, 18f, 18f);
                canvas.ClipPath(clipPath, antialias: true);
                canvas.DrawBitmap(logoBmp, logoRect);
                canvas.Restore();
            }
            else
            {
                DrawFallbackLogo(canvas, logoRect, palette);
            }
        }
        else
        {
            DrawFallbackLogo(canvas, logoRect, palette);
        }

        // Brand name
        using var brandFont = new SKFont(SKTypeface.FromFamilyName(null, SKFontStyle.Bold), 34f);
        using var brandPaint = new SKPaint { Color = palette.TextPrimary, IsAntialias = true };
        canvas.DrawText("SonoCode", left + 96f, top + 34f, brandFont, brandPaint);

        using var subFont = new SKFont(SKTypeface.Default, 22f);
        using var subPaint = new SKPaint { Color = palette.TextMuted, IsAntialias = true };
        canvas.DrawText("TARJETA SONORA", left + 96f, top + 66f, subFont, subPaint);

        // Duration pill on top-right
        var ts = TimeSpan.FromMilliseconds(durationMs);
        string durationText = $"{(int)ts.TotalMinutes:00}:{ts.Seconds:00}";
        var pillRect = new SKRect(SonoCodeConstants.CardWidth - 230f, top + 12f, SonoCodeConstants.CardWidth - 90f, top + 66f);

        using (var pillBg = new SKPaint { Color = palette.PillBackground, IsAntialias = true })
        using (var pillFont = new SKFont(SKTypeface.FromFamilyName(null, SKFontStyle.Bold), 30f))
        using (var pillText = new SKPaint { Color = palette.WaveStart, IsAntialias = true })
        {
            canvas.DrawRoundRect(pillRect, 27f, 27f, pillBg);
            canvas.DrawText(durationText, pillRect.MidX, pillRect.MidY + 10f, SKTextAlign.Center, pillFont, pillText);
        }

        // Audio Title
        using var titleFont = new SKFont(SKTypeface.FromFamilyName(null, SKFontStyle.Bold), 42f);
        using var titlePaint = new SKPaint { Color = palette.TextPrimary, IsAntialias = true };
        canvas.DrawText(title, left, 232f, titleFont, titlePaint);
    }

    private static void DrawFallbackLogo(SKCanvas canvas, SKRect rect, ThemePalette palette)
    {
        using var bg = new SKPaint { Color = new SKColor(0x0F, 0x17, 0x2A), IsAntialias = true };
        canvas.DrawRoundRect(rect, 18f, 18f, bg);

        using var barPaint = new SKPaint { IsAntialias = true };
        barPaint.Shader = SKShader.CreateLinearGradient(
            new SKPoint(rect.Left, rect.MidY),
            new SKPoint(rect.Right, rect.MidY),
            [palette.WaveStart, palette.WaveEnd],
            SKShaderTileMode.Clamp);

        float[] heights = [0.28f, 0.56f, 0.78f, 0.56f, 0.28f];
        float barW = 6f;
        float gap = 5f;
        float totalW = heights.Length * barW + (heights.Length - 1) * gap;
        float startX = rect.MidX - totalW / 2f;

        for (int i = 0; i < heights.Length; i++)
        {
            float h = rect.Height * heights[i];
            float x = startX + i * (barW + gap);
            canvas.DrawRoundRect(new SKRect(x, rect.MidY - h / 2f, x + barW, rect.MidY + h / 2f), 3f, 3f, barPaint);
        }
    }

    private static void DrawWaveform(SKCanvas canvas, float[] bars, ThemePalette palette)
    {
        float areaLeft = 90f;
        float areaTop = 285f;
        float areaWidth = 900f;
        float areaHeight = 560f;
        float centerY = areaTop + areaHeight / 2f;

        // Soft card container for waveform
        using (var cardBg = new SKPaint { Color = palette.WaveformSurface, IsAntialias = true })
        {
            canvas.DrawRoundRect(new SKRect(areaLeft, areaTop, areaLeft + areaWidth, areaTop + areaHeight), 26f, 26f, cardBg);
        }

        // Center baseline
        using (var linePaint = new SKPaint { Color = palette.SubtleBorder, StrokeWidth = 2f, IsAntialias = true })
        {
            canvas.DrawLine(areaLeft + 28f, centerY, areaLeft + areaWidth - 28f, centerY, linePaint);
        }

        int count = bars.Length > 0 ? bars.Length : SonoCodeConstants.WaveformBars;
        float innerLeft = areaLeft + 32f;
        float innerWidth = areaWidth - 64f;
        float slot = innerWidth / count;
        float barWidth = Math.Max(3f, slot * 0.62f);
        float maxHalfHeight = areaHeight * 0.41f;

        using var barPaint = new SKPaint { IsAntialias = true };
        barPaint.Shader = SKShader.CreateLinearGradient(
            new SKPoint(innerLeft, centerY),
            new SKPoint(innerLeft + innerWidth, centerY),
            [palette.WaveStart, palette.WaveEnd],
            SKShaderTileMode.Clamp);

        for (int i = 0; i < count; i++)
        {
            float amp = i < bars.Length ? Math.Clamp(bars[i], 0.05f, 1f) : 0.1f;
            float halfH = Math.Max(8f, amp * maxHalfHeight);
            float x = innerLeft + i * slot + (slot - barWidth) / 2f;
            var rect = new SKRect(x, centerY - halfH, x + barWidth, centerY + halfH);
            canvas.DrawRoundRect(rect, barWidth / 2f, barWidth / 2f, barPaint);
        }
    }

    private static ThemePalette GetPalette(CardTheme theme) => theme switch
    {
        CardTheme.EditorialPaper => new ThemePalette(
            BgTop: new SKColor(0xF8, 0xFA, 0xFC),
            BgBottom: new SKColor(0xE2, 0xE8, 0xF0),
            WaveformSurface: new SKColor(0xFF, 0xFF, 0xFF),
            SubtleBorder: new SKColor(0xCB, 0xD5, 0xE1),
            TextPrimary: new SKColor(0x0F, 0x17, 0x2A),
            TextMuted: new SKColor(0x47, 0x55, 0x69),
            PillBackground: new SKColor(0xE0, 0xF2, 0xFE),
            WaveStart: new SKColor(0x02, 0x84, 0xC7),
            WaveEnd: new SKColor(0x4F, 0x46, 0xE5)),

        CardTheme.NeonCyan => new ThemePalette(
            BgTop: new SKColor(0x06, 0x0B, 0x14),
            BgBottom: new SKColor(0x0B, 0x1A, 0x26),
            WaveformSurface: new SKColor(0x0E, 0x1F, 0x2E),
            SubtleBorder: new SKColor(0x16, 0x4E, 0x63),
            TextPrimary: new SKColor(0xEC, 0xFE, 0xFF),
            TextMuted: new SKColor(0x67, 0xE8, 0xF9),
            PillBackground: new SKColor(0x13, 0x33, 0x42),
            WaveStart: new SKColor(0x10, 0xB9, 0x81),
            WaveEnd: new SKColor(0x06, 0xB6, 0xD4)),

        _ => new ThemePalette(
            BgTop: new SKColor(0x0F, 0x17, 0x2A),
            BgBottom: new SKColor(0x1E, 0x1B, 0x4B),
            WaveformSurface: new SKColor(0x15, 0x1F, 0x38),
            SubtleBorder: new SKColor(0x33, 0x41, 0x55),
            TextPrimary: new SKColor(0xF8, 0xFA, 0xFC),
            TextMuted: new SKColor(0x94, 0xA3, 0xB8),
            PillBackground: new SKColor(0x1E, 0x29, 0x3B),
            WaveStart: new SKColor(0x22, 0xD3, 0xEE),
            WaveEnd: new SKColor(0x8B, 0x5C, 0xF6))
    };

    private sealed record ThemePalette(
        SKColor BgTop,
        SKColor BgBottom,
        SKColor WaveformSurface,
        SKColor SubtleBorder,
        SKColor TextPrimary,
        SKColor TextMuted,
        SKColor PillBackground,
        SKColor WaveStart,
        SKColor WaveEnd);
}
