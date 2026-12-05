using SkiaSharp;
using SonoCode.Core.Models;

namespace SonoCode.Core.Imaging;

public static class CardRenderer
{
    public static byte[] RenderCardPng(
        SpectralData spectralData,
        string title,
        CardTheme theme = CardTheme.TattooStencil,
        byte[]? logoPngBytes = null,
        byte[]? lpcPayload = null,
        byte[]? opusPayload = null,
        byte[]? snacNeuralPayload = null,
        byte[]? waveCodePayload = null,
        string? cloudQrText = null)
    {
        ArgumentNullException.ThrowIfNull(spectralData);

        var cleanTitle = string.IsNullOrWhiteSpace(title) ? string.Empty : title.Trim();
        if (cleanTitle.Length > 40)
            cleanTitle = cleanTitle[..39] + "…";

        using var surface = SKSurface.Create(new SKImageInfo(
            SonoCodeConstants.CardWidth,
            SonoCodeConstants.CardHeight,
            SKColorType.Rgba8888,
            SKAlphaType.Premul));
        var canvas = surface.Canvas;

        if (theme == CardTheme.TattooStencil)
        {
            RenderTattooStencil(canvas, spectralData, cleanTitle, lpcPayload, opusPayload, snacNeuralPayload, waveCodePayload, cloudQrText);
        }
        else
        {
            RenderStyledCard(canvas, spectralData, string.IsNullOrEmpty(cleanTitle) ? "Audio SonoCode" : cleanTitle, theme, logoPngBytes, lpcPayload, opusPayload, snacNeuralPayload, waveCodePayload, cloudQrText);
        }

        using var image = surface.Snapshot();
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    private static void RenderTattooStencil(SKCanvas canvas, SpectralData spectralData, string title, byte[]? lpcPayload, byte[]? opusPayload, byte[]? snacNeuralPayload, byte[]? waveCodePayload, string? cloudQrText)
    {
        // Pure white clean canvas — pure black ink, zero gray shades
        canvas.Clear(SKColors.White);

        var inkColor = new SKColor(0x0A, 0x0A, 0x0A);
        var ts = TimeSpan.FromMilliseconds(spectralData.DurationMs);
        string durationText = $"{(int)ts.TotalMinutes:00}:{ts.Seconds:00}";

        if (!string.IsNullOrEmpty(title))
        {
            using var titleFont = new SKFont(SKTypeface.FromFamilyName(null, SKFontStyle.Normal), 30f);
            using var durFont = new SKFont(SKTypeface.FromFamilyName(null, SKFontStyle.Normal), 24f);
            using var inkPaint = new SKPaint { Color = inkColor, IsAntialias = true };
            using var fineLine = new SKPaint { Color = inkColor, StrokeWidth = 1.6f, IsAntialias = true };

            canvas.DrawText(title, 96f, 96f, titleFont, inkPaint);
            canvas.DrawText(durationText, SonoCodeConstants.CardWidth - 96f, 96f, SKTextAlign.Right, durFont, inkPaint);
            canvas.DrawLine(96f, 114f, SonoCodeConstants.CardWidth - 96f, 114f, fineLine);
        }

        var rect = new SKRect(260f, 148f, 820f, 708f);
        if (!string.IsNullOrWhiteSpace(cloudQrText))
        {
            // Tiny 29x29 ECC-H (30% error correction) tattooable QR!
            QrOpusCodec.DrawRawQrText(canvas, cloudQrText, rect);
        }
        else if (waveCodePayload is { Length: > 0 })
        {
            SonoWaveCodec.DrawWaveCode(canvas, waveCodePayload);
        }
        else if (snacNeuralPayload is { Length: > 0 })
        {
            QrOpusCodec.DrawQrRegion(canvas, snacNeuralPayload, rect, isSnacNeural: true);
        }
        else if (opusPayload is { Length: > 0 })
        {
            QrOpusCodec.DrawQrRegion(canvas, opusPayload, rect, isSnacNeural: false);
        }
        else if (lpcPayload is { Length: > 0 })
        {
            SonoMatrixCodec.DrawMatrixRegion(canvas, lpcPayload, inkOnLight: true, targetRect: rect);
        }
        else
        {
            var waveData = TattooWaveCodec.FromSpectralData(spectralData);
            TattooWaveCodec.DrawWaveRegion(canvas, waveData, inkOnLight: true);
        }
    }

    private static void RenderStyledCard(
        SKCanvas canvas,
        SpectralData spectralData,
        string title,
        CardTheme theme,
        byte[]? logoPngBytes,
        byte[]? lpcPayload,
        byte[]? opusPayload,
        byte[]? snacNeuralPayload,
        byte[]? waveCodePayload,
        string? cloudQrText)
    {
        var palette = GetPalette(theme);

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
            canvas.DrawRoundRect(
                new SKRect(30, 30, SonoCodeConstants.CardWidth - 30, SonoCodeConstants.CardHeight - 30),
                32f, 32f, framePaint);
        }

        // Compact Branded Header
        DrawHeader(canvas, title, spectralData.DurationMs, palette, logoPngBytes);

        // Single Unified Scannable Pattern on a crisp pure-white high-contrast tile
        if (!string.IsNullOrWhiteSpace(cloudQrText))
        {
            var outerTile = new SKRect(262f, 152f, 818f, 680f);
            using (var tileBg = new SKPaint { Color = SKColors.White, IsAntialias = true })
            {
                canvas.DrawRoundRect(outerTile, 26f, 26f, tileBg);
            }

            var rect = new SKRect(298f, 174f, 782f, 658f);
            QrOpusCodec.DrawRawQrText(canvas, cloudQrText, rect);
        }
        else if (waveCodePayload is { Length: > 0 })
        {
            var outerTile = new SKRect(58f, 156f, 1022f, 666f);
            SonoWaveCodec.DrawWaveCode(canvas, waveCodePayload, outerTile);
        }
        else if (snacNeuralPayload is { Length: > 0 } || opusPayload is { Length: > 0 } || lpcPayload is { Length: > 0 })
        {
            var outerTile = new SKRect(262f, 152f, 818f, 680f);
            using (var tileBg = new SKPaint { Color = SKColors.White, IsAntialias = true })
            {
                canvas.DrawRoundRect(outerTile, 26f, 26f, tileBg);
            }

            var rect = new SKRect(298f, 174f, 782f, 658f); // 484x484 with generous white quiet zone
            if (snacNeuralPayload is { Length: > 0 })
                QrOpusCodec.DrawQrRegion(canvas, snacNeuralPayload, rect, isSnacNeural: true);
            else if (opusPayload is { Length: > 0 })
                QrOpusCodec.DrawQrRegion(canvas, opusPayload, rect, isSnacNeural: false);
            else
                SonoMatrixCodec.DrawMatrixRegion(canvas, lpcPayload!, inkOnLight: true, targetRect: rect);
        }
        else
        {
            bool inkOnLight = theme == CardTheme.EditorialPaper;
            var waveData = TattooWaveCodec.FromSpectralData(spectralData);
            TattooWaveCodec.DrawWaveRegion(
                canvas,
                waveData,
                inkOnLight: inkOnLight,
                accentStart: inkOnLight ? null : palette.WaveStart,
                accentEnd: inkOnLight ? null : palette.WaveEnd);
        }

        // Footer
        string footerLabel = !string.IsNullOrWhiteSpace(cloudQrText)
            ? "SONOCODE  •  QR TATUABLE 29x29 • AUDIO ORIGINAL HD CIFRADO"
            : waveCodePayload is { Length: > 0 }
                ? "SONOCODE  •  ONDA TATUABLE SIN QR 100% OFFLINE"
                : snacNeuralPayload is { Length: > 0 }
                    ? "SONOCODE  •  IA NEURAL SNAC 24KHZ EN QR 100% OFFLINE"
                    : "SONOCODE  •  AUDIO OPUS HD EN QR 100% OFFLINE";
        using var footerFont = new SKFont(SKTypeface.Default, 20f);
        using var footerPaint = new SKPaint { Color = palette.TextMuted, IsAntialias = true };
        {
            canvas.DrawText(footerLabel, 96f, 712f, footerFont, footerPaint);
        }
    }

    private static void DrawHeader(SKCanvas canvas, string title, int durationMs, ThemePalette palette, byte[]? logoPngBytes)
    {
        float left = 90f;
        float top = 66f;

        var logoRect = new SKRect(left, top, left + 68f, top + 68f);
        if (logoPngBytes is { Length: > 0 })
        {
            using var logoBmp = SKBitmap.Decode(logoPngBytes);
            if (logoBmp is not null)
            {
                canvas.Save();
                using var clipPath = new SKPath();
                clipPath.AddRoundRect(logoRect, 16f, 16f);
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

        using var titleFont = new SKFont(SKTypeface.FromFamilyName(null, SKFontStyle.Bold), 34f);
        using var titlePaint = new SKPaint { Color = palette.TextPrimary, IsAntialias = true };
        canvas.DrawText(title, left + 86f, top + 34f, titleFont, titlePaint);

        using var subFont = new SKFont(SKTypeface.Default, 20f);
        using var subPaint = new SKPaint { Color = palette.TextMuted, IsAntialias = true };
        canvas.DrawText("SonoCode", left + 86f, top + 62f, subFont, subPaint);

        var ts = TimeSpan.FromMilliseconds(durationMs);
        string durationText = $"{(int)ts.TotalMinutes:00}:{ts.Seconds:00}";
        var pillRect = new SKRect(SonoCodeConstants.CardWidth - 220f, top + 10f, SonoCodeConstants.CardWidth - 90f, top + 60f);

        using var pillBg = new SKPaint { Color = palette.PillBackground, IsAntialias = true };
        using var pillFont = new SKFont(SKTypeface.FromFamilyName(null, SKFontStyle.Bold), 28f);
        using var pillText = new SKPaint { Color = palette.WaveStart, IsAntialias = true };
        canvas.DrawRoundRect(pillRect, 25f, 25f, pillBg);
        canvas.DrawText(durationText, pillRect.MidX, pillRect.MidY + 9f, SKTextAlign.Center, pillFont, pillText);
    }

    private static void DrawFallbackLogo(SKCanvas canvas, SKRect rect, ThemePalette palette)
    {
        using var bg = new SKPaint { Color = new SKColor(0x0F, 0x17, 0x2A), IsAntialias = true };
        canvas.DrawRoundRect(rect, 16f, 16f, bg);

        using var barPaint = new SKPaint { IsAntialias = true };
        barPaint.Shader = SKShader.CreateLinearGradient(
            new SKPoint(rect.Left, rect.MidY),
            new SKPoint(rect.Right, rect.MidY),
            [palette.WaveStart, palette.WaveEnd],
            SKShaderTileMode.Clamp);

        float[] heights = [0.28f, 0.56f, 0.78f, 0.56f, 0.28f];
        float barW = 5.5f;
        float gap = 4.5f;
        float totalW = heights.Length * barW + (heights.Length - 1) * gap;
        float startX = rect.MidX - totalW / 2f;

        for (int i = 0; i < heights.Length; i++)
        {
            float h = rect.Height * heights[i];
            float x = startX + i * (barW + gap);
            canvas.DrawRoundRect(new SKRect(x, rect.MidY - h / 2f, x + barW, rect.MidY + h / 2f), 3f, 3f, barPaint);
        }
    }

    private static ThemePalette GetPalette(CardTheme theme) => theme switch
    {
        CardTheme.EditorialPaper => new ThemePalette(
            BgTop: new SKColor(0xF8, 0xFA, 0xFC),
            BgBottom: new SKColor(0xE2, 0xE8, 0xF0),
            SubtleBorder: new SKColor(0xCB, 0xD5, 0xE1),
            TextPrimary: new SKColor(0x0F, 0x17, 0x2A),
            TextMuted: new SKColor(0x47, 0x55, 0x69),
            PillBackground: new SKColor(0xE0, 0xF2, 0xFE),
            WaveStart: new SKColor(0x02, 0x84, 0xC7),
            WaveEnd: new SKColor(0x4F, 0x46, 0xE5)),

        CardTheme.NeonCyan => new ThemePalette(
            BgTop: new SKColor(0x06, 0x0B, 0x14),
            BgBottom: new SKColor(0x0B, 0x1A, 0x26),
            SubtleBorder: new SKColor(0x16, 0x4E, 0x63),
            TextPrimary: new SKColor(0xEC, 0xFE, 0xFF),
            TextMuted: new SKColor(0x67, 0xE8, 0xF9),
            PillBackground: new SKColor(0x13, 0x33, 0x42),
            WaveStart: new SKColor(0x10, 0xB9, 0x81),
            WaveEnd: new SKColor(0x06, 0xB6, 0xD4)),

        _ => new ThemePalette(
            BgTop: new SKColor(0x0F, 0x17, 0x2A),
            BgBottom: new SKColor(0x1E, 0x1B, 0x4B),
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
        SKColor SubtleBorder,
        SKColor TextPrimary,
        SKColor TextMuted,
        SKColor PillBackground,
        SKColor WaveStart,
        SKColor WaveEnd);
}
