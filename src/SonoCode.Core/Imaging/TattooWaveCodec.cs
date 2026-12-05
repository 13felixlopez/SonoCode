using SkiaSharp;
using SonoCode.Core.Models;

namespace SonoCode.Core.Imaging;

/// <summary>
/// WaveCode V2: Pure-ink binary soundwave pattern designed to be easy to tattoo,
/// print, and reliably scan with a phone camera (screens, paper, or skin).
/// Zero gray levels required: 100% solid ink vs background.
///
/// Layout inside 1080x760 card:
/// - 4 QR-style 1:1:3:1:1 finder markers at the corners
/// - 14 large binary metadata blocks (2 polarity anchors + 8-bit duration + 4-bit checksum)
/// - 48 vertical rounded bars centered on a baseline axis:
///     * Upper bar height = dominant pitch (110 Hz .. 2200 Hz, log scale)
///     * Lower bar height = loudness / RMS energy
/// </summary>
public static class TattooWaveCodec
{
    public const int WaveBarCount = 48;
    public const int MetaSlotCount = 14; // [0]=ON, [1]=OFF, [2..9]=Duration(8b), [10..13]=Checksum(4b)

    // Canonical region inside 1080x760 card
    public const float RegionLeft = 90f;
    public const float RegionTop = 185f;
    public const float RegionWidth = 900f;
    public const float RegionHeight = 470f;

    // 7-module QR-style finder marker (1:1:3:1:1), 8 px per module => 56x56 px
    public const float FiducialSize = 56f;
    public const float FiducialMargin = 16f;

    public static readonly SKPoint CanonicalTL = new(
        RegionLeft + FiducialMargin + FiducialSize / 2f,
        RegionTop + FiducialMargin + FiducialSize / 2f); // (134, 229)

    public static readonly SKPoint CanonicalTR = new(
        RegionLeft + RegionWidth - FiducialMargin - FiducialSize / 2f,
        RegionTop + FiducialMargin + FiducialSize / 2f); // (946, 229)

    public static readonly SKPoint CanonicalBL = new(
        RegionLeft + FiducialMargin + FiducialSize / 2f,
        RegionTop + RegionHeight - FiducialMargin - FiducialSize / 2f); // (134, 611)

    public static readonly SKPoint CanonicalBR = new(
        RegionLeft + RegionWidth - FiducialMargin - FiducialSize / 2f,
        RegionTop + RegionHeight - FiducialMargin - FiducialSize / 2f); // (946, 611)

    // Normalized quad coordinates (0..1 between fiducial centers)
    public const float MetaUStart = 0.14f;
    public const float MetaUEnd = 0.86f;
    public const float MetaVCenter = 0.015f;
    public const float MetaHalfHeightV = 0.042f;

    public const float BarsUStart = 0.055f;
    public const float BarsUEnd = 0.945f;
    public const float AxisV = 0.56f;
    public const float MaxUpperSpanV = 0.34f; // AxisV - 0.34 = 0.22 (leaves clear gap below metadata)
    public const float MaxLowerSpanV = 0.34f; // AxisV + 0.34 = 0.90 (stays well inside fiducials)
    public const float MinBarFraction = 0.10f;

    public static WaveCodeData FromSpectralData(SpectralData data)
    {
        ArgumentNullException.ThrowIfNull(data);

        var pitch = new float[WaveBarCount];
        var energy = new float[WaveBarCount];

        int specCols = data.SpectralGrid.GetLength(0);
        int specBands = data.SpectralGrid.GetLength(1);
        int waveLen = data.WaveformBars.Length;

        for (int i = 0; i < WaveBarCount; i++)
        {
            // Map bar i to waveform RMS
            float wavePos = (float)i / WaveBarCount * waveLen;
            int wStart = Math.Clamp((int)MathF.Floor(wavePos), 0, Math.Max(0, waveLen - 1));
            int wEnd = Math.Clamp((int)MathF.Ceiling((float)(i + 1) / WaveBarCount * waveLen), wStart + 1, waveLen);
            float rmsSum = 0f;
            for (int w = wStart; w < wEnd; w++)
                rmsSum += data.WaveformBars[w];
            float rms = wEnd > wStart ? rmsSum / (wEnd - wStart) : 0f;

            // Map bar i to spectral grid column(s) to extract dominant pitch
            int cStart = Math.Clamp((int)Math.Floor((double)i / WaveBarCount * specCols), 0, specCols - 1);
            int cEnd = Math.Clamp((int)Math.Ceiling((double)(i + 1) / WaveBarCount * specCols), cStart + 1, specCols);

            double weightedBand = 0;
            double totalWeight = 0;
            double maxBandWeight = 0;
            int peakBand = 0;

            for (int c = cStart; c < cEnd; c++)
            {
                for (int b = 0; b < specBands; b++)
                {
                    int lvl = data.SpectralGrid[c, b];
                    if (lvl <= 0) continue;
                    double w = lvl * lvl; // Emphasize dominant harmonics/fundamental
                    weightedBand += b * w;
                    totalWeight += w;
                    if (w > maxBandWeight)
                    {
                        maxBandWeight = w;
                        peakBand = b;
                    }
                }
            }

            float specEnergy = (float)Math.Clamp(totalWeight / ((cEnd - cStart) * specBands * 3.0), 0.0, 1.0);
            float combinedEnergy = waveLen > 0
                ? Math.Clamp(rms * 0.75f + specEnergy * 0.45f, 0f, 1f)
                : specEnergy;

            float normPitch;
            if (totalWeight > 0.01)
            {
                // Blend peak band (70%) and spectral centroid (30%) for musical clarity
                double centroid = weightedBand / totalWeight;
                double blendedBand = peakBand * 0.70 + centroid * 0.30;
                normPitch = (float)Math.Clamp(blendedBand / Math.Max(1, specBands - 1), 0.0, 1.0);
            }
            else
            {
                normPitch = 0.0f;
            }

            energy[i] = combinedEnergy;
            pitch[i] = combinedEnergy < 0.04f ? 0f : normPitch;
        }

        // Light temporal smoothing on pitch to avoid jarring single-bar jumps
        var smoothedPitch = new float[WaveBarCount];
        for (int i = 0; i < WaveBarCount; i++)
        {
            if (energy[i] < 0.04f)
            {
                smoothedPitch[i] = 0f;
                continue;
            }

            float sum = pitch[i] * 2f;
            float w = 2f;
            if (i > 0 && energy[i - 1] >= 0.04f) { sum += pitch[i - 1] * 0.5f; w += 0.5f; }
            if (i < WaveBarCount - 1 && energy[i + 1] >= 0.04f) { sum += pitch[i + 1] * 0.5f; w += 0.5f; }
            smoothedPitch[i] = Math.Clamp(sum / w, 0f, 1f);
        }

        return new WaveCodeData(data.DurationMs, smoothedPitch, energy);
    }

    public static byte ComputeDurationChecksum(int durationSeconds)
    {
        int d = Math.Clamp(durationSeconds, 1, SonoCodeConstants.MaxDurationSeconds);
        return (byte)(((d ^ 0x5A) + (d >> 3) + 3) & 0x0F);
    }

    public static void DrawWaveRegion(
        SKCanvas canvas,
        WaveCodeData data,
        bool inkOnLight,
        SKColor? accentStart = null,
        SKColor? accentEnd = null)
    {
        var regionRect = new SKRect(RegionLeft, RegionTop, RegionLeft + RegionWidth, RegionTop + RegionHeight);
        var bgColor = inkOnLight ? SKColors.White : new SKColor(0x0B, 0x10, 0x1B);
        var inkColor = inkOnLight ? new SKColor(0x0A, 0x0A, 0x0A) : new SKColor(0xF8, 0xFA, 0xFC);

        if (!inkOnLight)
        {
            using var bgPaint = new SKPaint { Color = bgColor, IsAntialias = true };
            using var borderPaint = new SKPaint
            {
                Color = new SKColor(0x1E, 0x29, 0x3B),
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 2f,
                IsAntialias = true
            };
            canvas.DrawRoundRect(regionRect, 22f, 22f, bgPaint);
            canvas.DrawRoundRect(regionRect, 22f, 22f, borderPaint);
        }

        // 1) Draw 4 QR-style 1:1:3:1:1 fiducial markers
        DrawFiducial(canvas, CanonicalTL, inkColor, bgColor);
        DrawFiducial(canvas, CanonicalTR, inkColor, bgColor);
        DrawFiducial(canvas, CanonicalBL, inkColor, bgColor);
        DrawFiducial(canvas, CanonicalBR, inkColor, bgColor);

        // 2) Draw 14 pure-ink binary metadata blocks between TL and TR
        int durationSec = data.DurationSeconds;
        byte checksum = ComputeDurationChecksum(durationSec);
        float metaUSpan = MetaUEnd - MetaUStart;
        float quadW = CanonicalTR.X - CanonicalTL.X;
        float quadH = CanonicalBL.Y - CanonicalTL.Y;
        float slotW = quadW * (metaUSpan / MetaSlotCount);
        float slotHalfH = quadH * MetaHalfHeightV;

        using var inkPaint = new SKPaint { Color = inkColor, IsAntialias = true };
        for (int s = 0; s < MetaSlotCount; s++)
        {
            bool isOn = s switch
            {
                0 => true,  // Polarity anchor ON
                1 => false, // Polarity anchor OFF
                >= 2 and <= 9 => ((durationSec >> (9 - s)) & 1) == 1,
                _ => ((checksum >> (13 - s)) & 1) == 1
            };

            if (!isOn) continue;

            float u = MetaUStart + (s + 0.5f) * (metaUSpan / MetaSlotCount);
            var center = MapQuad(CanonicalTL, CanonicalTR, CanonicalBL, CanonicalBR, u, MetaVCenter);
            var rect = new SKRect(
                center.X - slotW * 0.36f,
                center.Y - slotHalfH,
                center.X + slotW * 0.36f,
                center.Y + slotHalfH);
            canvas.DrawRoundRect(rect, 4f, 4f, inkPaint);
        }

        // 3) Draw subtle clean horizontal baseline axis through the wave
        var axisLeft = MapQuad(CanonicalTL, CanonicalTR, CanonicalBL, CanonicalBR, BarsUStart - 0.015f, AxisV);
        var axisRight = MapQuad(CanonicalTL, CanonicalTR, CanonicalBL, CanonicalBR, BarsUEnd + 0.015f, AxisV);
        using (var axisPaint = new SKPaint
        {
            Color = inkColor,
            StrokeWidth = 4f,
            StrokeCap = SKStrokeCap.Round,
            IsAntialias = true
        })
        {
            canvas.DrawLine(axisLeft, axisRight, axisPaint);
        }

        // 4) Draw 48 pure-ink vertical soundwave bars (upper = pitch, lower = energy)
        float barsUSpan = BarsUEnd - BarsUStart;
        float barStepPx = quadW * (barsUSpan / WaveBarCount);
        float barWidthPx = barStepPx * 0.62f; // ~9.3 px wide, ~5.7 px gap -> crisp for tattooing

        using var barPaint = new SKPaint { Color = inkColor, IsAntialias = true };
        if (!inkOnLight && accentStart.HasValue && accentEnd.HasValue)
        {
            // Keep high luminance on dark themes so adaptive threshold always sees solid light bars
            barPaint.Shader = SKShader.CreateLinearGradient(
                new SKPoint(CanonicalTL.X, CanonicalTL.Y),
                new SKPoint(CanonicalTR.X, CanonicalBL.Y),
                [accentStart.Value, accentEnd.Value],
                SKShaderTileMode.Clamp);
        }

        for (int c = 0; c < WaveBarCount; c++)
        {
            float u = BarsUStart + (c + 0.5f) * (barsUSpan / WaveBarCount);
            float pVal = Math.Clamp(c < data.PitchTrack.Length ? data.PitchTrack[c] : 0f, 0f, 1f);
            float eVal = Math.Clamp(c < data.EnergyTrack.Length ? data.EnergyTrack[c] : 0f, 0f, 1f);

            float upperFrac = MinBarFraction + pVal * (1f - MinBarFraction);
            float lowerFrac = MinBarFraction + eVal * (1f - MinBarFraction);

            float vTop = AxisV - upperFrac * MaxUpperSpanV;
            float vBot = AxisV + lowerFrac * MaxLowerSpanV;

            var topPt = MapQuad(CanonicalTL, CanonicalTR, CanonicalBL, CanonicalBR, u, vTop);
            var botPt = MapQuad(CanonicalTL, CanonicalTR, CanonicalBL, CanonicalBR, u, vBot);

            var barRect = new SKRect(
                topPt.X - barWidthPx / 2f,
                topPt.Y,
                botPt.X + barWidthPx / 2f,
                botPt.Y);

            float radius = barWidthPx * 0.48f;
            canvas.DrawRoundRect(barRect, radius, radius, barPaint);
        }
    }

    private static void DrawFiducial(SKCanvas canvas, SKPoint center, SKColor inkColor, SKColor bgColor)
    {
        // Exact 1:1:3:1:1 proportions (7 modules total)
        float mod = FiducialSize / 7f;
        float rOuter = mod * 3.5f; // 7 modules diameter
        float rMid = mod * 2.5f;   // 5 modules diameter
        float rInner = mod * 1.5f; // 3 modules diameter

        using var ink = new SKPaint { Color = inkColor, IsAntialias = false };
        using var bg = new SKPaint { Color = bgColor, IsAntialias = false };

        canvas.DrawRect(center.X - rOuter, center.Y - rOuter, rOuter * 2f, rOuter * 2f, ink);
        canvas.DrawRect(center.X - rMid, center.Y - rMid, rMid * 2f, rMid * 2f, bg);
        canvas.DrawRect(center.X - rInner, center.Y - rInner, rInner * 2f, rInner * 2f, ink);
    }

    public static bool TryDecode(SKBitmap bitmap, out WaveCodeData? waveData, out string? error)
    {
        waveData = null;
        error = null;

        if (bitmap is null || bitmap.Width < 120 || bitmap.Height < 120)
        {
            error = "La imagen es demasiado pequeña para contener un SonoCode.";
            return false;
        }

        var luma = ToLuminanceBuffer(bitmap, out int width, out int height);
        var integral = BuildIntegralImage(luma, width, height);

        // Adaptive window ~ 1/10 of smaller dimension (covers fiducial + surrounding background)
        int winRadius = Math.Clamp(Math.Min(width, height) / 14, 12, 64);

        // Try multiple sensitivity levels for dark-on-light (tattoo/paper) and light-on-dark (dark cards)
        // Starting with balanced thresholds, then slightly more sensitive for low-contrast photos/skin
        (bool darkInk, int delta)[] passes =
        [
            (true, 14),   // Black ink on white / skin (standard)
            (false, 14),  // Light bars on dark panel (standard)
            (true, 8),    // Low-contrast tattoo / faded ink / dim skin
            (false, 8),   // Dim screen photo of dark card
            (true, 22),   // High-glare screen photo of light card
            (false, 22)   // High-glare screen photo of dark card
        ];

        foreach (var (darkInk, delta) in passes)
        {
            var inkMask = BuildAdaptiveInkMask(luma, integral, width, height, winRadius, darkInk, delta);

            if (TryDecodeFromMask(inkMask, width, height, out waveData))
                return true;
        }

        error = "No se detectó un SonoCode reconocible. Asegúrate de enfocar bien la onda y los 4 marcadores de esquina.";
        return false;
    }

    private static bool TryDecodeFromMask(byte[] inkMask, int width, int height, out WaveCodeData? waveData)
    {
        waveData = null;

        // 1) Find 1:1:3:1:1 fiducial candidates
        var clusters = FindFiducialClusters(inkMask, width, height);
        if (clusters.Count >= 4)
        {
            // Try top candidate quads (up to top 10 clusters -> max 210 combinations, very fast)
            int limit = Math.Min(clusters.Count, 10);
            var quadCandidates = new List<(SKPoint tl, SKPoint tr, SKPoint bl, SKPoint br, float score)>();

            for (int a = 0; a < limit; a++)
            for (int b = a + 1; b < limit; b++)
            for (int c = b + 1; c < limit; c++)
            for (int d = c + 1; d < limit; d++)
            {
                if (TryOrderQuad(clusters[a], clusters[b], clusters[c], clusters[d], width, height,
                        out var tl, out var tr, out var bl, out var br, out float score))
                {
                    quadCandidates.Add((tl, tr, bl, br, score));
                }
            }

            foreach (var q in quadCandidates.OrderByDescending(x => x.score))
            {
                // Try all 4 rotations of the quad (handles upside-down or 90-degree rotated camera photos)
                if (TrySampleQuadAllRotations(inkMask, width, height, q.tl, q.tr, q.bl, q.br, out waveData))
                    return true;
            }
        }

        // 2) Fallback: exact canonical coordinates (cropped screenshot / direct card render)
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

            if (TrySampleQuad(inkMask, width, height, cTL, cTR, cBL, cBR, out waveData))
                return true;
        }

        return false;
    }

    private static bool TrySampleQuadAllRotations(
        byte[] inkMask, int width, int height,
        SKPoint tl, SKPoint tr, SKPoint bl, SKPoint br,
        out WaveCodeData? result)
    {
        // 0° (normal)
        if (TrySampleQuad(inkMask, width, height, tl, tr, bl, br, out result)) return true;
        // 180° (upside down)
        if (TrySampleQuad(inkMask, width, height, br, bl, tr, tl, out result)) return true;
        // 90° CW
        if (TrySampleQuad(inkMask, width, height, bl, tl, br, tr, out result)) return true;
        // 270° CW
        if (TrySampleQuad(inkMask, width, height, tr, br, tl, bl, out result)) return true;

        result = null;
        return false;
    }

    private static bool TrySampleQuad(
        byte[] inkMask, int width, int height,
        SKPoint tl, SKPoint tr, SKPoint bl, SKPoint br,
        out WaveCodeData? result)
    {
        result = null;

        float quadW = Distance(tl, tr);
        float quadH = Distance(tl, bl);
        if (quadW < 80f || quadH < 40f)
            return false;

        // Expected aspect ratio of WaveCode quad is ~2.12 (812 / 382). Allow wide perspective margin.
        float ratio = quadW / quadH;
        if (ratio < 1.15f || ratio > 3.6f)
            return false;

        // Sample 14 binary metadata slots
        float metaUSpan = MetaUEnd - MetaUStart;
        int sampleR = Math.Clamp((int)Math.Round(quadW * 0.006f), 1, 6);
        var slotDensity = new float[MetaSlotCount];

        for (int s = 0; s < MetaSlotCount; s++)
        {
            float u = MetaUStart + (s + 0.5f) * (metaUSpan / MetaSlotCount);
            var p = MapQuad(tl, tr, bl, br, u, MetaVCenter);
            slotDensity[s] = SampleInkDensity(inkMask, width, height, p.X, p.Y, sampleR);
        }

        // Validate anchors: slot 0 must be INK (> 0.52), slot 1 must be BG (< 0.45)
        if (slotDensity[0] < 0.52f || slotDensity[1] > 0.45f)
            return false;

        float bitThreshold = (slotDensity[0] + slotDensity[1]) * 0.5f;
        int durationSec = 0;
        for (int i = 0; i < 8; i++)
        {
            durationSec = (durationSec << 1) | (slotDensity[2 + i] >= bitThreshold ? 1 : 0);
        }

        int checksum = 0;
        for (int i = 0; i < 4; i++)
        {
            checksum = (checksum << 1) | (slotDensity[10 + i] >= bitThreshold ? 1 : 0);
        }

        if (durationSec < 1 || durationSec > SonoCodeConstants.MaxDurationSeconds)
            return false;

        if (checksum != ComputeDurationChecksum(durationSec))
            return false;

        // Read 48 soundwave bars: measure ink extent above and below AxisV
        var pitchTrack = new float[WaveBarCount];
        var energyTrack = new float[WaveBarCount];

        float barsUSpan = BarsUEnd - BarsUStart;
        float barStepU = barsUSpan / WaveBarCount;
        int barRadius = Math.Clamp((int)Math.Round(quadW * barStepU * 0.16f), 1, 4);
        const int Steps = 24;

        for (int c = 0; c < WaveBarCount; c++)
        {
            float uCenter = BarsUStart + (c + 0.5f) * barStepU;

            float upperExtent = MeasureBarExtent(inkMask, width, height, tl, tr, bl, br, uCenter, AxisV, -MaxUpperSpanV, Steps, barRadius);
            float lowerExtent = MeasureBarExtent(inkMask, width, height, tl, tr, bl, br, uCenter, AxisV, +MaxLowerSpanV, Steps, barRadius);

            pitchTrack[c] = Math.Clamp((upperExtent - MinBarFraction) / (1f - MinBarFraction), 0f, 1f);
            energyTrack[c] = Math.Clamp((lowerExtent - MinBarFraction) / (1f - MinBarFraction), 0f, 1f);
        }

        result = new WaveCodeData(durationSec * 1000, pitchTrack, energyTrack);
        return true;
    }

    private static float MeasureBarExtent(
        byte[] inkMask, int width, int height,
        SKPoint tl, SKPoint tr, SKPoint bl, SKPoint br,
        float u, float vStart, float vDelta, int steps, int radius)
    {
        int furthestInkStep = 0;
        int consecutiveMisses = 0;

        for (int s = 1; s <= steps; s++)
        {
            float t = (float)s / steps;
            float v = vStart + vDelta * t;
            var pt = MapQuad(tl, tr, bl, br, u, v);
            float density = SampleInkDensity(inkMask, width, height, pt.X, pt.Y, radius);

            if (density >= 0.42f)
            {
                furthestInkStep = s;
                consecutiveMisses = 0;
            }
            else
            {
                consecutiveMisses++;
                // Allow a 1-step gap for skin pores/screen glare, stop after 2 consecutive misses
                if (consecutiveMisses >= 2 && s > 2)
                    break;
            }
        }

        return (float)furthestInkStep / steps;
    }

    private static List<SKPoint> FindFiducialClusters(byte[] inkMask, int width, int height)
    {
        var candidates = new List<SKPoint>();
        int stepY = Math.Max(2, height / 360);
        int minTotal = Math.Max(14, Math.Min(width, height) / 60);
        int maxTotal = Math.Min(width, height) / 4;

        for (int y = 4; y < height - 4; y += stepY)
        {
            int rowOffset = y * width;
            var runs = new List<(byte isInk, int start, int length)>();
            byte current = inkMask[rowOffset];
            int runStart = 0;

            for (int x = 1; x < width; x++)
            {
                byte v = inkMask[rowOffset + x];
                if (v != current)
                {
                    runs.Add((current, runStart, x - runStart));
                    current = v;
                    runStart = x;
                }
            }
            runs.Add((current, runStart, width - runStart));

            // Search for INK - BG - INK - BG - INK with ~1:1:3:1:1 ratio
            for (int i = 0; i <= runs.Count - 5; i++)
            {
                if (runs[i].isInk == 0 || runs[i + 1].isInk != 0 || runs[i + 2].isInk == 0 || runs[i + 3].isInk != 0 || runs[i + 4].isInk == 0)
                    continue;

                int r0 = runs[i].length;
                int r1 = runs[i + 1].length;
                int r2 = runs[i + 2].length;
                int r3 = runs[i + 3].length;
                int r4 = runs[i + 4].length;

                int total = r0 + r1 + r2 + r3 + r4;
                if (total < minTotal || total > maxTotal)
                    continue;

                double unit = total / 7.0;
                if (!Matches11311(r0, r1, r2, r3, r4, unit))
                    continue;

                float cx = runs[i + 2].start + r2 / 2f;
                if (VerifyVertical11311(inkMask, width, height, (int)cx, y, total, out float cy))
                {
                    candidates.Add(new SKPoint(cx, cy));
                }
            }
        }

        if (candidates.Count < 4)
            return [];

        return ClusterPoints(candidates, Math.Max(10f, Math.Min(width, height) * 0.025f));
    }

    private static bool Matches11311(int r0, int r1, int r2, int r3, int r4, double unit)
    {
        return r0 >= unit * 0.40 && r0 <= unit * 1.85
            && r1 >= unit * 0.40 && r1 <= unit * 1.85
            && r2 >= unit * 1.65 && r2 <= unit * 4.50
            && r3 >= unit * 0.40 && r3 <= unit * 1.85
            && r4 >= unit * 0.40 && r4 <= unit * 1.85;
    }

    private static bool VerifyVertical11311(
        byte[] inkMask, int width, int height, int cx, int y, int expectedTotal, out float cy)
    {
        cy = y;
        int halfSearch = Math.Min((int)(expectedTotal * 1.15), height / 3);
        int yMin = Math.Max(0, y - halfSearch);
        int yMax = Math.Min(height - 1, y + halfSearch);

        var runs = new List<(byte isInk, int start, int length)>();
        byte current = inkMask[yMin * width + cx];
        int runStart = yMin;

        for (int yy = yMin + 1; yy <= yMax; yy++)
        {
            byte v = inkMask[yy * width + cx];
            if (v != current)
            {
                runs.Add((current, runStart, yy - runStart));
                current = v;
                runStart = yy;
            }
        }
        runs.Add((current, runStart, yMax - runStart + 1));

        for (int i = 0; i <= runs.Count - 5; i++)
        {
            if (runs[i].isInk == 0 || runs[i + 1].isInk != 0 || runs[i + 2].isInk == 0 || runs[i + 3].isInk != 0 || runs[i + 4].isInk == 0)
                continue;

            int centerStart = runs[i + 2].start;
            int centerEnd = centerStart + runs[i + 2].length;
            if (y < centerStart || y > centerEnd)
                continue;

            int total = runs[i].length + runs[i + 1].length + runs[i + 2].length + runs[i + 3].length + runs[i + 4].length;
            if (Math.Abs(total - expectedTotal) > expectedTotal * 0.45)
                continue;

            double unit = total / 7.0;
            if (!Matches11311(runs[i].length, runs[i + 1].length, runs[i + 2].length, runs[i + 3].length, runs[i + 4].length, unit))
                continue;

            cy = centerStart + runs[i + 2].length / 2f;
            return true;
        }

        return false;
    }

    private static bool TryOrderQuad(
        SKPoint p0, SKPoint p1, SKPoint p2, SKPoint p3,
        int width, int height,
        out SKPoint tl, out SKPoint tr, out SKPoint bl, out SKPoint br,
        out float score)
    {
        tl = tr = bl = br = default;
        score = 0f;

        // Sort points around their centroid by angle (clockwise in image coordinates: Y down)
        float cx = (p0.X + p1.X + p2.X + p3.X) * 0.25f;
        float cy = (p0.Y + p1.Y + p2.Y + p3.Y) * 0.25f;

        SKPoint[] pts = [p0, p1, p2, p3];
        Array.Sort(pts, (a, b) => MathF.Atan2(a.Y - cy, a.X - cx).CompareTo(MathF.Atan2(b.Y - cy, b.X - cx)));

        // Rotate array so index 0 is closest to top-left (smallest X + Y)
        int tlIdx = 0;
        float minSum = pts[0].X + pts[0].Y;
        for (int i = 1; i < 4; i++)
        {
            float s = pts[i].X + pts[i].Y;
            if (s < minSum)
            {
                minSum = s;
                tlIdx = i;
            }
        }

        tl = pts[tlIdx];
        tr = pts[(tlIdx + 1) % 4];
        br = pts[(tlIdx + 2) % 4];
        bl = pts[(tlIdx + 3) % 4];

        // Validate side lengths and approximate rectangle/trapezoid symmetry
        float topW = Distance(tl, tr);
        float botW = Distance(bl, br);
        float leftH = Distance(tl, bl);
        float rightH = Distance(tr, br);

        float minSide = Math.Min(Math.Min(topW, botW), Math.Min(leftH, rightH));
        if (minSide < Math.Min(width, height) * 0.08f)
            return false;

        float wRatio = Math.Max(topW, botW) / Math.Max(1f, Math.Min(topW, botW));
        float hRatio = Math.Max(leftH, rightH) / Math.Max(1f, Math.Min(leftH, rightH));
        if (wRatio > 1.75f || hRatio > 1.75f)
            return false;

        float avgW = (topW + botW) * 0.5f;
        float avgH = (leftH + rightH) * 0.5f;
        float aspect = Math.Max(avgW, avgH) / Math.Max(1f, Math.Min(avgW, avgH));
        if (aspect < 1.15f || aspect > 3.6f)
            return false;

        // Prefer larger quads whose aspect ratio is closer to canonical ~2.12
        float aspectPenalty = 1f / (1f + MathF.Abs(aspect - 2.12f));
        score = avgW * avgH * aspectPenalty;
        return true;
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

    private static long[] BuildIntegralImage(byte[] luma, int width, int height)
    {
        int stride = width + 1;
        var integral = new long[(height + 1) * stride];

        for (int y = 0; y < height; y++)
        {
            long rowSum = 0;
            int srcRow = y * width;
            int dstRow = (y + 1) * stride;
            int prevRow = y * stride;

            for (int x = 0; x < width; x++)
            {
                rowSum += luma[srcRow + x];
                integral[dstRow + x + 1] = integral[prevRow + x + 1] + rowSum;
            }
        }

        return integral;
    }

    private static byte[] BuildAdaptiveInkMask(
        byte[] luma, long[] integral, int width, int height,
        int radius, bool darkInkOnLight, int minDelta)
    {
        var mask = new byte[width * height];
        int stride = width + 1;

        for (int y = 0; y < height; y++)
        {
            int y1 = Math.Max(0, y - radius);
            int y2 = Math.Min(height - 1, y + radius);
            int row1 = y1 * stride;
            int row2 = (y2 + 1) * stride;
            int lumaRow = y * width;

            for (int x = 0; x < width; x++)
            {
                int x1 = Math.Max(0, x - radius);
                int x2 = Math.Min(width - 1, x + radius);

                int count = (x2 - x1 + 1) * (y2 - y1 + 1);
                long sum = integral[row2 + x2 + 1]
                         - integral[row1 + x2 + 1]
                         - integral[row2 + x1]
                         + integral[row1 + x1];

                int localMean = (int)(sum / count);
                int val = luma[lumaRow + x];

                bool isInk = darkInkOnLight
                    ? val < localMean - minDelta
                    : val > localMean + minDelta;

                mask[lumaRow + x] = isInk ? (byte)1 : (byte)0;
            }
        }

        return mask;
    }

    private static float SampleInkDensity(byte[] inkMask, int width, int height, float fx, float fy, int radius)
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
                sum += inkMask[row + x];
                count++;
            }
        }

        return count > 0 ? (float)sum / count : 0f;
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

    private static float Distance(SKPoint a, SKPoint b)
    {
        float dx = a.X - b.X;
        float dy = a.Y - b.Y;
        return MathF.Sqrt(dx * dx + dy * dy);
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
