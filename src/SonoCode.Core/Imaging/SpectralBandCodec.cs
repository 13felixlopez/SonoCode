using SkiaSharp;
using SonoCode.Core.Models;

namespace SonoCode.Core.Imaging;

public static class SpectralBandCodec
{
    // Fixed canonical layout inside 1080x760 unified single-pattern card
    public const float RegionLeft = 90f;
    public const float RegionTop = 190f;
    public const float RegionWidth = 900f;
    public const float RegionHeight = 460f;

    public const float FiducialSize = 42f;
    public const float FiducialMargin = 15f;

    // Centers of the 4 fiducials in card coordinates
    public static readonly SKPoint CanonicalTL = new(RegionLeft + FiducialMargin + FiducialSize / 2f, RegionTop + FiducialMargin + FiducialSize / 2f); // (126, 966)
    public static readonly SKPoint CanonicalTR = new(RegionLeft + RegionWidth - FiducialMargin - FiducialSize / 2f, RegionTop + FiducialMargin + FiducialSize / 2f); // (954, 966)
    public static readonly SKPoint CanonicalBL = new(RegionLeft + FiducialMargin + FiducialSize / 2f, RegionTop + RegionHeight - FiducialMargin - FiducialSize / 2f); // (126, 1334)
    public static readonly SKPoint CanonicalBR = new(RegionLeft + RegionWidth - FiducialMargin - FiducialSize / 2f, RegionTop + RegionHeight - FiducialMargin - FiducialSize / 2f); // (954, 1334)

    // 4-level high-contrast luminance palette (dark theme: approx luma 26, 98, 174, 246)
    public static readonly SKColor[] LevelColors =
    [
        new SKColor(0x16, 0x1B, 0x26), // Level 0 - dark
        new SKColor(0x36, 0x62, 0x9C), // Level 1 - low
        new SKColor(0x38, 0xC6, 0xD9), // Level 2 - mid
        new SKColor(0xF2, 0xFA, 0xFF)  // Level 3 - bright
    ];

    // 4-level inverted ink-on-light palette for Tattoo Stencil (approx luma 255, 180, 96, 12)
    public static readonly SKColor[] TattooLevelColors =
    [
        new SKColor(0xFF, 0xFF, 0xFF), // Level 0 - skin/paper (empty)
        new SKColor(0xB4, 0xB4, 0xB4), // Level 1 - fine stipple
        new SKColor(0x60, 0x60, 0x60), // Level 2 - medium ink
        new SKColor(0x0A, 0x0A, 0x0A)  // Level 3 - solid black ink
    ];

    public const int MetadataSlots = 16; // 4 calibration + 8 duration bits + 4 checksum bits
    public const float MetaUStart = 0.08f;
    public const float MetaUEnd = 0.92f;
    public const float MetaVCenter = 0.09f;
    public const float MetaHeightV = 0.075f;

    public const float GridUStart = 0.055f;
    public const float GridUEnd = 0.945f;
    public const float GridVStart = 0.20f;
    public const float GridVEnd = 0.94f;

    public static byte ComputeDurationChecksum(int durationSeconds)
    {
        int d = Math.Clamp(durationSeconds, 1, SonoCodeConstants.MaxDurationSeconds);
        return (byte)(((d ^ 0xA5) + (d >> 4)) & 0x0F);
    }

    public static void DrawSpectralRegion(SKCanvas canvas, SpectralData data, bool inkOnLight = false)
    {
        var regionRect = new SKRect(RegionLeft, RegionTop, RegionLeft + RegionWidth, RegionTop + RegionHeight);
        if (!inkOnLight)
        {
            using var bgPaint = new SKPaint { Color = new SKColor(0x0B, 0x10, 0x1B), IsAntialias = true };
            using var borderPaint = new SKPaint { Color = new SKColor(0x1E, 0x29, 0x3B), Style = SKPaintStyle.Stroke, StrokeWidth = 2f, IsAntialias = true };
            canvas.DrawRoundRect(regionRect, 20f, 20f, bgPaint);
            canvas.DrawRoundRect(regionRect, 20f, 20f, borderPaint);
        }

        // Draw 4 concentric fiducials
        DrawFiducial(canvas, CanonicalTL, inkOnLight);
        DrawFiducial(canvas, CanonicalTR, inkOnLight);
        DrawFiducial(canvas, CanonicalBL, inkOnLight);
        DrawFiducial(canvas, CanonicalBR, inkOnLight);

        var palette = inkOnLight ? TattooLevelColors : LevelColors;

        // Draw calibration & metadata row
        int durationSec = data.DurationSeconds;
        byte checksum = ComputeDurationChecksum(durationSec);

        float uSpan = MetaUEnd - MetaUStart;
        float slotWidthPx = (CanonicalTR.X - CanonicalTL.X) * (uSpan / MetadataSlots);
        float slotHeightPx = (CanonicalBL.Y - CanonicalTL.Y) * MetaHeightV;

        for (int s = 0; s < MetadataSlots; s++)
        {
            float u = MetaUStart + (s + 0.5f) * (uSpan / MetadataSlots);
            var center = MapQuad(CanonicalTL, CanonicalTR, CanonicalBL, CanonicalBR, u, MetaVCenter);

            byte level;
            if (s < 4)
            {
                level = (byte)s; // Calibration patches 0, 1, 2, 3
            }
            else if (s < 12)
            {
                int bitIndex = 11 - s; // MSB first (bit 7..0)
                level = ((durationSec >> bitIndex) & 1) == 1 ? (byte)3 : (byte)0;
            }
            else
            {
                int bitIndex = 15 - s; // bit 3..0
                level = ((checksum >> bitIndex) & 1) == 1 ? (byte)3 : (byte)0;
            }

            if (inkOnLight && level == 0)
                continue; // Leave paper/skin clean

            using var paint = new SKPaint { Color = palette[level], IsAntialias = false };
            var rect = new SKRect(
                center.X - slotWidthPx * 0.42f,
                center.Y - slotHeightPx * 0.45f,
                center.X + slotWidthPx * 0.42f,
                center.Y + slotHeightPx * 0.45f);
            canvas.DrawRect(rect, paint);
        }

        // Draw 64 x 16 spectral grid
        int cols = SonoCodeConstants.SpectralColumns;
        int bands = SonoCodeConstants.SpectralBands;
        float gridUSpan = GridUEnd - GridUStart;
        float gridVSpan = GridVEnd - GridVStart;

        float cellW = (CanonicalTR.X - CanonicalTL.X) * (gridUSpan / cols);
        float cellH = (CanonicalBL.Y - CanonicalTL.Y) * (gridVSpan / bands);

        using var cellPaint = new SKPaint { IsAntialias = false };
        for (int c = 0; c < cols; c++)
        {
            float u = GridUStart + (c + 0.5f) * (gridUSpan / cols);
            for (int b = 0; b < bands; b++)
            {
                // Band 0 (lowest freq) at bottom, Band 15 (highest freq) at top
                float v = GridVEnd - (b + 0.5f) * (gridVSpan / bands);
                var center = MapQuad(CanonicalTL, CanonicalTR, CanonicalBL, CanonicalBR, u, v);

                byte level = (byte)Math.Clamp(data.SpectralGrid[c, b], (byte)0, (byte)3);
                if (inkOnLight && level == 0)
                    continue; // Leave paper/skin clean

                cellPaint.Color = palette[level];

                var rect = new SKRect(
                    center.X - cellW * 0.42f,
                    center.Y - cellH * 0.42f,
                    center.X + cellW * 0.42f,
                    center.Y + cellH * 0.42f);
                float radius = Math.Min(rect.Width, rect.Height) * 0.35f;
                canvas.DrawRoundRect(rect, radius, radius, cellPaint);
            }
        }
    }

    public static bool TryDecode(SKBitmap bitmap, out SpectralData? spectralData, out string? error)
    {
        spectralData = null;
        error = null;

        if (bitmap is null || bitmap.Width < 120 || bitmap.Height < 120)
        {
            error = "La imagen es demasiado pequeña para contener una tarjeta SonoCode.";
            return false;
        }

        // Build grayscale luminance map
        var luma = ToLuminanceBuffer(bitmap, out int width, out int height);

        // 1) Try standard polarity (light bars on dark panel)
        if (TryDecodeLumaBuffer(luma, width, height, out spectralData))
            return true;

        // 2) Try inverted polarity (black ink on white paper / skin — Tattoo Stencil)
        var inverted = new byte[luma.Length];
        for (int i = 0; i < luma.Length; i++)
            inverted[i] = (byte)(255 - luma[i]);

        if (TryDecodeLumaBuffer(inverted, width, height, out spectralData))
            return true;

        error = "No se detectó una tarjeta SonoCode reconocible en esta imagen.";
        return false;
    }

    private static bool TryDecodeLumaBuffer(byte[] luma, int width, int height, out SpectralData? spectralData)
    {
        spectralData = null;

        if (TryFindFiducials(luma, width, height, out var tl, out var tr, out var bl, out var br))
        {
            if (TrySampleQuad(luma, width, height, tl, tr, bl, br, out spectralData))
                return true;
        }

        float aspect = (float)width / height;
        float expectedAspect = (float)SonoCodeConstants.CardWidth / SonoCodeConstants.CardHeight;
        if (Math.Abs(aspect - expectedAspect) < 0.08f)
        {
            float sx = (float)width / SonoCodeConstants.CardWidth;
            float sy = (float)height / SonoCodeConstants.CardHeight;
            var cTL = new SKPoint(CanonicalTL.X * sx, CanonicalTL.Y * sy);
            var cTR = new SKPoint(CanonicalTR.X * sx, CanonicalTR.Y * sy);
            var cBL = new SKPoint(CanonicalBL.X * sx, CanonicalBL.Y * sy);
            var cBR = new SKPoint(CanonicalBR.X * sx, CanonicalBR.Y * sy);

            if (TrySampleQuad(luma, width, height, cTL, cTR, cBL, cBR, out spectralData))
                return true;
        }

        return false;
    }

    private static void DrawFiducial(SKCanvas canvas, SKPoint center, bool inkOnLight)
    {
        float halfOuter = FiducialSize / 2f;      // 21 px -> 42x42
        float halfMid = FiducialSize * 0.34f;     // ~14.3 px -> ~28.6x28.6
        float halfInner = FiducialSize * 0.19f;   // ~8 px -> 16x16

        using var primary = new SKPaint { Color = inkOnLight ? new SKColor(0x0A, 0x0A, 0x0A) : SKColors.White, IsAntialias = false };
        using var contrast = new SKPaint { Color = inkOnLight ? SKColors.White : SKColors.Black, IsAntialias = false };

        canvas.DrawRect(center.X - halfOuter, center.Y - halfOuter, halfOuter * 2f, halfOuter * 2f, primary);
        canvas.DrawRect(center.X - halfMid, center.Y - halfMid, halfMid * 2f, halfMid * 2f, contrast);
        canvas.DrawRect(center.X - halfInner, center.Y - halfInner, halfInner * 2f, halfInner * 2f, primary);
    }

    private static bool TrySampleQuad(
        byte[] luma, int width, int height,
        SKPoint tl, SKPoint tr, SKPoint bl, SKPoint br,
        out SpectralData? result)
    {
        result = null;

        // Read 16 metadata slots
        float uSpan = MetaUEnd - MetaUStart;
        var slotLuma = new double[MetadataSlots];
        for (int s = 0; s < MetadataSlots; s++)
        {
            float u = MetaUStart + (s + 0.5f) * (uSpan / MetadataSlots);
            var p = MapQuad(tl, tr, bl, br, u, MetaVCenter);
            slotLuma[s] = SamplePatch(luma, width, height, p.X, p.Y, radius: 2);
        }

        // Calibration patches: L0 < L1 < L2 < L3
        double l0 = slotLuma[0];
        double l1 = slotLuma[1];
        double l2 = slotLuma[2];
        double l3 = slotLuma[3];

        if (!(l0 + 10 < l1 && l1 + 10 < l2 && l2 + 10 < l3))
            return false;

        double bitThreshold = (l0 + l3) * 0.5;
        int durationSec = 0;
        for (int i = 0; i < 8; i++)
        {
            durationSec = (durationSec << 1) | (slotLuma[4 + i] >= bitThreshold ? 1 : 0);
        }

        int checksum = 0;
        for (int i = 0; i < 4; i++)
        {
            checksum = (checksum << 1) | (slotLuma[12 + i] >= bitThreshold ? 1 : 0);
        }

        if (durationSec < 1 || durationSec > SonoCodeConstants.MaxDurationSeconds)
            return false;

        if (checksum != ComputeDurationChecksum(durationSec))
            return false;

        // Thresholds for 4 discrete levels
        double t01 = (l0 + l1) * 0.5;
        double t12 = (l1 + l2) * 0.5;
        double t23 = (l2 + l3) * 0.5;

        int cols = SonoCodeConstants.SpectralColumns;
        int bands = SonoCodeConstants.SpectralBands;
        float gridUSpan = GridUEnd - GridUStart;
        float gridVSpan = GridVEnd - GridVStart;

        var grid = new byte[cols, bands];
        var waveformBars = new float[SonoCodeConstants.WaveformBars];

        for (int c = 0; c < cols; c++)
        {
            float u = GridUStart + (c + 0.5f) * (gridUSpan / cols);
            double colEnergy = 0;
            for (int b = 0; b < bands; b++)
            {
                float v = GridVEnd - (b + 0.5f) * (gridVSpan / bands);
                var p = MapQuad(tl, tr, bl, br, u, v);
                double val = SamplePatch(luma, width, height, p.X, p.Y, radius: 1);

                byte level = val < t01 ? (byte)0
                    : val < t12 ? (byte)1
                    : val < t23 ? (byte)2
                    : (byte)3;
                grid[c, b] = level;
                colEnergy += level;
            }

            int barIndex = Math.Clamp((int)((double)c / cols * waveformBars.Length), 0, waveformBars.Length - 1);
            waveformBars[barIndex] = Math.Max(waveformBars[barIndex], (float)(colEnergy / (bands * 3.0)));
        }

        result = new SpectralData(durationSec * 1000, waveformBars, grid);
        return true;
    }

    private static bool TryFindFiducials(
        byte[] luma, int width, int height,
        out SKPoint tl, out SKPoint tr, out SKPoint bl, out SKPoint br)
    {
        tl = tr = bl = br = default;

        // Scan horizontal lines for concentric Light-Dark-Light-Dark-Light pattern
        var candidates = new List<SKPoint>();
        int stepY = Math.Max(2, height / 300);

        for (int y = 6; y < height - 6; y += stepY)
        {
            int rowOffset = y * width;
            // Compute local adaptive threshold per row
            long sum = 0;
            for (int x = 0; x < width; x += 4)
                sum += luma[rowOffset + x];
            double rowMean = sum / Math.Max(1.0, width / 4.0);
            int thresh = (int)Math.Clamp(rowMean + 25, 95, 195);

            var runs = new List<(bool isLight, int start, int length)>();
            bool currentLight = luma[rowOffset] >= thresh;
            int runStart = 0;

            for (int x = 1; x < width; x++)
            {
                bool isLight = luma[rowOffset + x] >= thresh;
                if (isLight != currentLight)
                {
                    runs.Add((currentLight, runStart, x - runStart));
                    currentLight = isLight;
                    runStart = x;
                }
            }
            runs.Add((currentLight, runStart, width - runStart));

            // Look for Light - Dark - Light - Dark - Light (white border, black ring, white center, black ring, white border)
            for (int i = 0; i <= runs.Count - 5; i++)
            {
                if (!runs[i].isLight || runs[i + 1].isLight || !runs[i + 2].isLight || runs[i + 3].isLight || !runs[i + 4].isLight)
                    continue;

                int r0 = runs[i].length;
                int r1 = runs[i + 1].length;
                int r2 = runs[i + 2].length;
                int r3 = runs[i + 3].length;
                int r4 = runs[i + 4].length;

                int total = r0 + r1 + r2 + r3 + r4;
                if (total < 14 || total > width / 4)
                    continue;

                // Expected proportions: outer ~0.16, dark ~0.15, center ~0.38, dark ~0.15, outer ~0.16
                double unit = total / 6.2;
                bool ratioOk =
                    r0 >= unit * 0.45 && r0 <= unit * 1.9 &&
                    r1 >= unit * 0.45 && r1 <= unit * 1.9 &&
                    r2 >= unit * 1.3 && r2 <= unit * 3.5 &&
                    r3 >= unit * 0.45 && r3 <= unit * 1.9 &&
                    r4 >= unit * 0.45 && r4 <= unit * 1.9;

                if (!ratioOk)
                    continue;

                float cx = runs[i + 2].start + r2 / 2f;
                if (VerifyVerticalFiducial(luma, width, height, (int)cx, y, total, thresh, out float cy))
                {
                    candidates.Add(new SKPoint(cx, cy));
                }
            }
        }

        if (candidates.Count < 4)
            return false;

        // Cluster nearby detections into distinct fiducial centers
        var clusters = ClusterPoints(candidates, Math.Max(10f, width * 0.02f));
        if (clusters.Count < 4)
            return false;

        // Pick extreme corners among clusters (best bounding quad)
        tl = clusters.OrderBy(p => p.X + p.Y).First();
        tr = clusters.OrderByDescending(p => p.X - p.Y).First();
        bl = clusters.OrderByDescending(p => p.Y - p.X).First();
        br = clusters.OrderByDescending(p => p.X + p.Y).First();

        // Validate geometry: TR right of TL, BL below TL, reasonable aspect ratio
        float topW = tr.X - tl.X;
        float leftH = bl.Y - tl.Y;
        if (topW < width * 0.2f || leftH < height * 0.08f)
            return false;

        return true;
    }

    private static bool VerifyVerticalFiducial(
        byte[] luma, int width, int height, int cx, int y, int expectedTotal, int thresh, out float cy)
    {
        cy = y;
        int halfSearch = Math.Min(expectedTotal, height / 3);
        int yMin = Math.Max(0, y - halfSearch);
        int yMax = Math.Min(height - 1, y + halfSearch);

        var runs = new List<(bool isLight, int start, int length)>();
        bool currentLight = luma[yMin * width + cx] >= thresh;
        int runStart = yMin;

        for (int yy = yMin + 1; yy <= yMax; yy++)
        {
            bool isLight = luma[yy * width + cx] >= thresh;
            if (isLight != currentLight)
            {
                runs.Add((currentLight, runStart, yy - runStart));
                currentLight = isLight;
                runStart = yy;
            }
        }
        runs.Add((currentLight, runStart, yMax - runStart + 1));

        for (int i = 0; i <= runs.Count - 5; i++)
        {
            if (!runs[i].isLight || runs[i + 1].isLight || !runs[i + 2].isLight || runs[i + 3].isLight || !runs[i + 4].isLight)
                continue;

            int centerStart = runs[i + 2].start;
            int centerEnd = centerStart + runs[i + 2].length;
            if (y < centerStart || y > centerEnd)
                continue;

            int total = runs[i].length + runs[i + 1].length + runs[i + 2].length + runs[i + 3].length + runs[i + 4].length;
            if (Math.Abs(total - expectedTotal) <= expectedTotal * 0.45)
            {
                cy = centerStart + runs[i + 2].length / 2f;
                return true;
            }
        }

        return false;
    }

    private static List<SKPoint> ClusterPoints(List<SKPoint> points, float mergeRadius)
    {
        var clusters = new List<(double sumX, double sumY, int count)>();
        float rSq = mergeRadius * mergeRadius;

        foreach (var p in points)
        {
            int matched = -1;
            for (int i = 0; i < clusters.Count; i++)
            {
                double cx = clusters[i].sumX / clusters[i].count;
                double cy = clusters[i].sumY / clusters[i].count;
                double dx = p.X - cx;
                double dy = p.Y - cy;
                if (dx * dx + dy * dy <= rSq)
                {
                    matched = i;
                    break;
                }
            }

            if (matched >= 0)
            {
                var c = clusters[matched];
                clusters[matched] = (c.sumX + p.X, c.sumY + p.Y, c.count + 1);
            }
            else
            {
                clusters.Add((p.X, p.Y, 1));
            }
        }

        return clusters
            .OrderByDescending(c => c.count)
            .Select(c => new SKPoint((float)(c.sumX / c.count), (float)(c.sumY / c.count)))
            .ToList();
    }

    private static SKPoint MapQuad(SKPoint tl, SKPoint tr, SKPoint bl, SKPoint br, float u, float v)
    {
        float topX = tl.X + (tr.X - tl.X) * u;
        float topY = tl.Y + (tr.Y - tl.Y) * u;
        float botX = bl.X + (br.X - bl.X) * u;
        float botY = bl.Y + (br.Y - bl.Y) * u;

        return new SKPoint(
            topX + (botX - topX) * v,
            topY + (botY - topY) * v);
    }

    private static double SamplePatch(byte[] luma, int width, int height, float fx, float fy, int radius)
    {
        int cx = Math.Clamp((int)Math.Round(fx), 0, width - 1);
        int cy = Math.Clamp((int)Math.Round(fy), 0, height - 1);
        int sum = 0;
        int count = 0;

        for (int dy = -radius; dy <= radius; dy++)
        {
            int y = cy + dy;
            if (y < 0 || y >= height) continue;
            int row = y * width;
            for (int dx = -radius; dx <= radius; dx++)
            {
                int x = cx + dx;
                if (x < 0 || x >= width) continue;
                sum += luma[row + x];
                count++;
            }
        }

        return count > 0 ? (double)sum / count : 0.0;
    }

    private static byte[] ToLuminanceBuffer(SKBitmap bitmap, out int width, out int height)
    {
        width = bitmap.Width;
        height = bitmap.Height;
        var pixels = bitmap.Pixels;
        var luma = new byte[width * height];

        for (int i = 0; i < pixels.Length; i++)
        {
            var c = pixels[i];
            luma[i] = (byte)((c.Red * 77 + c.Green * 150 + c.Blue * 29) >> 8);
        }

        return luma;
    }
}
