using SkiaSharp;

namespace SonoCode.Core.Imaging;

/// <summary>
/// SonoWaveCodec: Ultra-clean, tattoo-friendly optical audio code with ZERO QR squares!
/// Uses 3 minimalist horizontal soundwave lines of vertical rounded bars (60 bars/row = 180 simple strokes)
/// in pure solid ink (zero gray shades), inspired by Spotify Codes & Soundwave Tattoos.
///
/// Each vertical bar encodes 6 bits purely in its geometry:
/// - Upper height above the row axis: 8 discrete levels (3 bits)
/// - Lower height below the row axis: 8 discrete levels (3 bits)
/// Total capacity = 180 * 6 = 1,080 bits = 135 bytes (up to 115 bytes payload + 2B header + 18B Reed-Solomon ECC).
/// Reed-Solomon corrects up to 9 corrupted bytes (~12 imperfect bars due to tattoo healing or screen glare).
/// </summary>
public static class SonoWaveCodec
{
    public const int RowCount = 3;
    public const int BarsPerRow = 60;
    public const int TotalBars = RowCount * BarsPerRow; // 180 bars
    public const int TotalEncodedBytes = (TotalBars * 6) / 8; // 135 bytes
    public const int RsEccBytes = 18; // Corrects up to 9 completely corrupted bytes
    public const int HeaderBytes = 2; // [0]=Magic 0x57 ('W'), [1]=PayloadLen
    public const int MaxPayloadBytes = TotalEncodedBytes - RsEccBytes - HeaderBytes; // 115 bytes

    private const byte MagicByte = 0x57; // 'W'
    private const int Levels = 8; // 0..7 (3 bits per half-bar)

    // Canonical card layout inside 1080x760
    public const float RegionLeft = 74f;
    public const float RegionTop = 172f;
    public const float RegionWidth = 932f;
    public const float RegionHeight = 476f;
    public const float FiducialSize = 48f;
    public const float FiducialMargin = 14f;

    public static readonly SKPoint CanonicalTL = new(
        RegionLeft + FiducialMargin + FiducialSize / 2f,
        RegionTop + FiducialMargin + FiducialSize / 2f); // (112, 210)

    public static readonly SKPoint CanonicalTR = new(
        RegionLeft + RegionWidth - FiducialMargin - FiducialSize / 2f,
        RegionTop + FiducialMargin + FiducialSize / 2f); // (968, 210)

    public static readonly SKPoint CanonicalBL = new(
        RegionLeft + FiducialMargin + FiducialSize / 2f,
        RegionTop + RegionHeight - FiducialMargin - FiducialSize / 2f); // (112, 610)

    public static readonly SKPoint CanonicalBR = new(
        RegionLeft + RegionWidth - FiducialMargin - FiducialSize / 2f,
        RegionTop + RegionHeight - FiducialMargin - FiducialSize / 2f); // (968, 610)

    // Normalized quad coordinates (0..1 between fiducial centers)
    private const float BarUStart = 0.065f;
    private const float BarUEnd = 0.935f;
    private static readonly float[] RowAxesV = [0.20f, 0.50f, 0.80f];
    private const float MaxHalfSpanV = 0.125f; // Each row spans +-0.125V (~50 px up and ~50 px down, clear gap between rows)
    private const float MinFrac = 0.18f;       // Level 0 = 18% height, Level 7 = 100% height (~11.7% per discrete step)

    public static byte[] BuildCodeword(byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (payload.Length == 0 || payload.Length > MaxPayloadBytes)
            throw new ArgumentOutOfRangeException(nameof(payload), $"SonoWave soporta entre 1 y {MaxPayloadBytes} bytes (recibido {payload.Length}).");

        var dataBlock = new byte[TotalEncodedBytes - RsEccBytes]; // 117 bytes
        dataBlock[0] = MagicByte;
        dataBlock[1] = (byte)payload.Length;
        Buffer.BlockCopy(payload, 0, dataBlock, HeaderBytes, payload.Length);

        // Deterministic padding for unused tail bytes so visual bars stay aesthetically balanced
        for (int i = HeaderBytes + payload.Length; i < dataBlock.Length; i++)
            dataBlock[i] = (byte)((i * 73 + 41) & 0xFF);

        // XOR mask with deterministic pattern to avoid flat runs of identical heights
        var rsCodeword = ReedSolomonCodec.EncodeBlock(dataBlock, RsEccBytes);
        for (int i = 0; i < rsCodeword.Length; i++)
            rsCodeword[i] ^= MaskByte(i);

        return rsCodeword;
    }

    public static void DrawWaveCode(SKCanvas canvas, byte[] payload, SKRect? outerTileRect = null)
    {
        var codeword = BuildCodeword(payload);

        var inkColor = new SKColor(0x0A, 0x0A, 0x0A);
        var bgColor = SKColors.White;

        if (outerTileRect.HasValue)
        {
            using var tileBg = new SKPaint { Color = bgColor, IsAntialias = true };
            canvas.DrawRoundRect(outerTileRect.Value, 26f, 26f, tileBg);
        }

        // 1) Draw 4 clean rounded 1:1:3:1:1 corner markers
        DrawFiducial(canvas, CanonicalTL, inkColor, bgColor);
        DrawFiducial(canvas, CanonicalTR, inkColor, bgColor);
        DrawFiducial(canvas, CanonicalBL, inkColor, bgColor);
        DrawFiducial(canvas, CanonicalBR, inkColor, bgColor);

        // 2) Unpack 135 bytes into 180 bars (6 bits per bar: 3 bits upper, 3 bits lower)
        float quadW = CanonicalTR.X - CanonicalTL.X;
        float barUSpan = BarUEnd - BarUStart;
        float barStepPx = quadW * (barUSpan / BarsPerRow);
        float barWidthPx = barStepPx * 0.58f; // Crisp stroke with generous whitespace between bars

        using var axisPaint = new SKPaint
        {
            Color = inkColor,
            StrokeWidth = 3.2f,
            StrokeCap = SKStrokeCap.Round,
            IsAntialias = true
        };
        using var barPaint = new SKPaint { Color = inkColor, IsAntialias = true };

        int bitPos = 0;
        for (int row = 0; row < RowCount; row++)
        {
            float vAxis = RowAxesV[row];
            var axisL = MapQuad(CanonicalTL, CanonicalTR, CanonicalBL, CanonicalBR, BarUStart - 0.012f, vAxis);
            var axisR = MapQuad(CanonicalTL, CanonicalTR, CanonicalBL, CanonicalBR, BarUEnd + 0.012f, vAxis);
            canvas.DrawLine(axisL, axisR, axisPaint);

            for (int col = 0; col < BarsPerRow; col++)
            {
                int upperLvl = ReadBits(codeword, ref bitPos, 3); // 0..7
                int lowerLvl = ReadBits(codeword, ref bitPos, 3); // 0..7

                float upperFrac = MinFrac + (upperLvl / 7f) * (1f - MinFrac);
                float lowerFrac = MinFrac + (lowerLvl / 7f) * (1f - MinFrac);

                float u = BarUStart + (col + 0.5f) * (barUSpan / BarsPerRow);
                var topPt = MapQuad(CanonicalTL, CanonicalTR, CanonicalBL, CanonicalBR, u, vAxis - upperFrac * MaxHalfSpanV);
                var botPt = MapQuad(CanonicalTL, CanonicalTR, CanonicalBL, CanonicalBR, u, vAxis + lowerFrac * MaxHalfSpanV);

                var barRect = new SKRect(
                    topPt.X - barWidthPx * 0.5f,
                    topPt.Y,
                    botPt.X + barWidthPx * 0.5f,
                    botPt.Y);
                canvas.DrawRoundRect(barRect, barWidthPx * 0.48f, barWidthPx * 0.48f, barPaint);
            }
        }
    }

    public static bool TryDecode(SKBitmap bitmap, out byte[]? payload, out string? error)
    {
        payload = null;
        error = null;

        if (bitmap is null || bitmap.Width < 160 || bitmap.Height < 120)
        {
            error = "La imagen es demasiado pequeña para leer la onda SonoWave.";
            return false;
        }

        var luma = ToLuminanceBuffer(bitmap, out int width, out int height);
        var integral = BuildIntegralImage(luma, width, height);
        int winRadius = Math.Clamp(Math.Min(width, height) / 15, 12, 56);

        (bool darkInk, int delta)[] passes =
        [
            (true, 14),
            (true, 8),
            (true, 22),
            (false, 14),
            (false, 8)
        ];

        foreach (var (darkInk, delta) in passes)
        {
            var inkMask = BuildAdaptiveInkMask(luma, integral, width, height, winRadius, darkInk, delta);
            var clusters = FindFiducialClusters(inkMask, width, height);

            if (clusters.Count >= 4)
            {
                int limit = Math.Min(clusters.Count, 10);
                var quads = new List<(SKPoint tl, SKPoint tr, SKPoint br, SKPoint bl, float score)>();

                for (int a = 0; a < limit; a++)
                for (int b = a + 1; b < limit; b++)
                for (int c = b + 1; c < limit; c++)
                for (int d = c + 1; d < limit; d++)
                {
                    if (TryOrderWaveQuad(clusters[a], clusters[b], clusters[c], clusters[d], width, height,
                            out var tl, out var tr, out var br, out var bl, out float score))
                    {
                        quads.Add((tl, tr, br, bl, score));
                    }
                }

                foreach (var q in quads.OrderByDescending(x => x.score))
                {
                    if (TryDecodeQuadAllRotations(inkMask, width, height, q.tl, q.tr, q.br, q.bl, out payload))
                        return true;
                }
            }

            // 3-corner recovery fallback if screen glare/shadow hides 1 corner
            if (clusters.Count >= 3)
            {
                int limit3 = Math.Min(clusters.Count, 8);
                for (int a = 0; a < limit3; a++)
                for (int b = a + 1; b < limit3; b++)
                for (int c = b + 1; c < limit3; c++)
                {
                    if (TryReconstructWaveQuadFromThree(clusters[a], clusters[b], clusters[c], width, height,
                            out var tl, out var tr, out var br, out var bl))
                    {
                        if (TryDecodeQuadAllRotations(inkMask, width, height, tl, tr, br, bl, out payload))
                            return true;
                    }
                }
            }
        }

        error = "No se detectó una onda SonoWave reconocible.";
        return false;
    }

    private static bool TryDecodeQuadAllRotations(
        byte[] inkMask, int width, int height,
        SKPoint tl, SKPoint tr, SKPoint br, SKPoint bl,
        out byte[]? payload)
    {
        if (TryDecodeQuad(inkMask, width, height, tl, tr, br, bl, out payload)) return true;
        if (TryDecodeQuad(inkMask, width, height, br, bl, tl, tr, out payload)) return true;
        if (TryDecodeQuad(inkMask, width, height, bl, tl, tr, br, out payload)) return true;
        if (TryDecodeQuad(inkMask, width, height, tr, br, bl, tl, out payload)) return true;
        payload = null;
        return false;
    }

    private static bool TryDecodeQuad(
        byte[] inkMask, int width, int height,
        SKPoint tl, SKPoint tr, SKPoint br, SKPoint bl,
        out byte[]? payload)
    {
        payload = null;

        float quadW = Distance(tl, tr);
        float quadH = Distance(tl, bl);
        if (quadW < 120f || quadH < 50f)
            return false;

        // Canonical quad aspect ratio = 856 / 400 = 2.14
        float ratio = quadW / quadH;
        if (ratio < 1.25f || ratio > 3.5f)
            return false;

        if (!TryComputeHomography(
                new SKPoint(0f, 0f), new SKPoint(1f, 0f), new SKPoint(1f, 1f), new SKPoint(0f, 1f),
                tl, tr, br, bl, out var h))
        {
            return false;
        }

        var codeword = new byte[TotalEncodedBytes];
        float barUSpan = BarUEnd - BarUStart;
        float barStepU = barUSpan / BarsPerRow;
        int sampleR = Math.Clamp((int)Math.Round(quadW * barStepU * 0.14f), 1, 3);
        int bitPos = 0;

        for (int row = 0; row < RowCount; row++)
        {
            float vAxis = RowAxesV[row];
            for (int col = 0; col < BarsPerRow; col++)
            {
                float u = BarUStart + (col + 0.5f) * barStepU;
                int upperLvl = MeasureDiscreteLevel(inkMask, width, height, h, u, vAxis, -MaxHalfSpanV, sampleR);
                int lowerLvl = MeasureDiscreteLevel(inkMask, width, height, h, u, vAxis, +MaxHalfSpanV, sampleR);

                WriteBits(codeword, ref bitPos, upperLvl, 3);
                WriteBits(codeword, ref bitPos, lowerLvl, 3);
            }
        }

        // Unmask and Reed-Solomon error-correct
        for (int i = 0; i < codeword.Length; i++)
            codeword[i] ^= MaskByte(i);

        if (!ReedSolomonCodec.TryDecodeBlock(codeword, RsEccBytes, out var dataBlock) || dataBlock is null)
            return false;

        if (dataBlock[0] != MagicByte)
            return false;

        int payloadLen = dataBlock[1];
        if (payloadLen < 1 || payloadLen > MaxPayloadBytes)
            return false;

        payload = dataBlock.AsSpan(HeaderBytes, payloadLen).ToArray();
        return true;
    }

    private static int MeasureDiscreteLevel(
        byte[] inkMask, int width, int height, double[] h,
        float u, float vAxis, float vMaxDelta, int radius)
    {
        // Measure continuous ink extent from the axis outward in 28 fine steps
        const int FineSteps = 28;
        int furthest = 0;
        int misses = 0;

        for (int s = 1; s <= FineSteps; s++)
        {
            float frac = (float)s / FineSteps;
            float v = vAxis + vMaxDelta * frac;
            Project(h, u, v, out float px, out float py);
            float density = SampleInkDensity(inkMask, width, height, px, py, radius);

            if (density >= 0.42f)
            {
                furthest = s;
                misses = 0;
            }
            else
            {
                misses++;
                if (misses >= 2 && s > 3)
                    break;
            }
        }

        float measuredFrac = (float)furthest / FineSteps;
        float norm = (measuredFrac - MinFrac) / (1f - MinFrac);
        return Math.Clamp((int)MathF.Round(norm * (Levels - 1)), 0, Levels - 1);
    }

    private static void DrawFiducial(SKCanvas canvas, SKPoint center, SKColor inkColor, SKColor bgColor)
    {
        float mod = FiducialSize / 7f;
        float rOuter = mod * 3.5f;
        float rMid = mod * 2.5f;
        float rInner = mod * 1.5f;

        using var ink = new SKPaint { Color = inkColor, IsAntialias = true };
        using var bg = new SKPaint { Color = bgColor, IsAntialias = true };

        canvas.DrawRoundRect(new SKRect(center.X - rOuter, center.Y - rOuter, center.X + rOuter, center.Y + rOuter), mod * 0.9f, mod * 0.9f, ink);
        canvas.DrawRoundRect(new SKRect(center.X - rMid, center.Y - rMid, center.X + rMid, center.Y + rMid), mod * 0.55f, mod * 0.55f, bg);
        canvas.DrawRoundRect(new SKRect(center.X - rInner, center.Y - rInner, center.X + rInner, center.Y + rInner), mod * 0.45f, mod * 0.45f, ink);
    }

    private static byte MaskByte(int index) => (byte)(((index * 167 + 89) ^ (index >> 1)) & 0xFF);

    private static void WriteBits(byte[] buffer, ref int bitPos, int value, int bitCount)
    {
        for (int i = bitCount - 1; i >= 0; i--)
        {
            if (((value >> i) & 1) != 0)
                buffer[bitPos >> 3] |= (byte)(1 << (7 - (bitPos & 7)));
            bitPos++;
        }
    }

    private static int ReadBits(byte[] buffer, ref int bitPos, int bitCount)
    {
        int val = 0;
        for (int i = 0; i < bitCount; i++)
        {
            int bit = (buffer[bitPos >> 3] >> (7 - (bitPos & 7))) & 1;
            val = (val << 1) | bit;
            bitPos++;
        }
        return val;
    }

    private static void Project(double[] h, double u, double v, out float px, out float py)
    {
        double w = h[6] * u + h[7] * v + 1.0;
        px = (float)((h[0] * u + h[1] * v + h[2]) / w);
        py = (float)((h[3] * u + h[4] * v + h[5]) / w);
    }

    private static bool TryComputeHomography(
        SKPoint s0, SKPoint s1, SKPoint s2, SKPoint s3,
        SKPoint d0, SKPoint d1, SKPoint d2, SKPoint d3,
        out double[] h)
    {
        h = new double[8];
        SKPoint[] src = [s0, s1, s2, s3];
        SKPoint[] dst = [d0, d1, d2, d3];

        var a = new double[8, 9];
        for (int i = 0; i < 4; i++)
        {
            double x = src[i].X, y = src[i].Y;
            double u = dst[i].X, v = dst[i].Y;
            int r1 = i * 2;
            a[r1, 0] = x; a[r1, 1] = y; a[r1, 2] = 1;
            a[r1, 6] = -u * x; a[r1, 7] = -u * y; a[r1, 8] = u;
            int r2 = r1 + 1;
            a[r2, 3] = x; a[r2, 4] = y; a[r2, 5] = 1;
            a[r2, 6] = -v * x; a[r2, 7] = -v * y; a[r2, 8] = v;
        }

        for (int col = 0; col < 8; col++)
        {
            int pivot = col;
            double maxVal = Math.Abs(a[col, col]);
            for (int row = col + 1; row < 8; row++)
            {
                double val = Math.Abs(a[row, col]);
                if (val > maxVal) { maxVal = val; pivot = row; }
            }
            if (maxVal < 1e-10) return false;
            if (pivot != col)
                for (int k = col; k < 9; k++) (a[col, k], a[pivot, k]) = (a[pivot, k], a[col, k]);

            double diag = a[col, col];
            for (int k = col; k < 9; k++) a[col, k] /= diag;

            for (int row = 0; row < 8; row++)
            {
                if (row == col) continue;
                double factor = a[row, col];
                if (Math.Abs(factor) < 1e-12) continue;
                for (int k = col; k < 9; k++) a[row, k] -= factor * a[col, k];
            }
        }

        for (int i = 0; i < 8; i++) h[i] = a[i, 8];
        return true;
    }

    private static List<SKPoint> FindFiducialClusters(byte[] inkMask, int width, int height)
    {
        var candidates = new List<SKPoint>();
        int stepY = Math.Max(1, height / 450);
        int minTotal = Math.Max(14, Math.Min(width, height) / 70);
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

            for (int i = 0; i <= runs.Count - 5; i++)
            {
                if (runs[i].isInk == 0 || runs[i + 1].isInk != 0 || runs[i + 2].isInk == 0 || runs[i + 3].isInk != 0 || runs[i + 4].isInk == 0)
                    continue;

                int r0 = runs[i].length, r1 = runs[i + 1].length, r2 = runs[i + 2].length, r3 = runs[i + 3].length, r4 = runs[i + 4].length;
                int total = r0 + r1 + r2 + r3 + r4;
                if (total < minTotal || total > maxTotal) continue;

                double unit = total / 7.0;
                if (!Matches11311(r0, r1, r2, r3, r4, unit)) continue;

                float cx = runs[i + 2].start + r2 / 2f;
                if (VerifyVertical11311(inkMask, width, height, (int)cx, y, total, out float cy))
                    candidates.Add(new SKPoint(cx, cy));
            }
        }

        if (candidates.Count < 3) return [];
        return ClusterPoints(candidates, Math.Max(8f, Math.Min(width, height) * 0.02f));
    }

    private static bool Matches11311(int r0, int r1, int r2, int r3, int r4, double unit) =>
        r0 >= unit * 0.38 && r0 <= unit * 1.90
        && r1 >= unit * 0.38 && r1 <= unit * 1.90
        && r2 >= unit * 1.60 && r2 <= unit * 4.55
        && r3 >= unit * 0.38 && r3 <= unit * 1.90
        && r4 >= unit * 0.38 && r4 <= unit * 1.90;

    private static bool VerifyVertical11311(byte[] inkMask, int width, int height, int cx, int y, int expectedTotal, out float cy)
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
            if (y < centerStart || y > centerEnd) continue;

            int total = runs[i].length + runs[i + 1].length + runs[i + 2].length + runs[i + 3].length + runs[i + 4].length;
            if (Math.Abs(total - expectedTotal) > expectedTotal * 0.45) continue;

            double unit = total / 7.0;
            if (!Matches11311(runs[i].length, runs[i + 1].length, runs[i + 2].length, runs[i + 3].length, runs[i + 4].length, unit))
                continue;

            cy = centerStart + runs[i + 2].length / 2f;
            return true;
        }
        return false;
    }

    private static bool TryOrderWaveQuad(
        SKPoint p0, SKPoint p1, SKPoint p2, SKPoint p3,
        int width, int height,
        out SKPoint tl, out SKPoint tr, out SKPoint br, out SKPoint bl,
        out float score)
    {
        tl = tr = br = bl = default;
        score = 0f;

        float cx = (p0.X + p1.X + p2.X + p3.X) * 0.25f;
        float cy = (p0.Y + p1.Y + p2.Y + p3.Y) * 0.25f;
        SKPoint[] pts = [p0, p1, p2, p3];
        Array.Sort(pts, (a, b) => MathF.Atan2(a.Y - cy, a.X - cx).CompareTo(MathF.Atan2(b.Y - cy, b.X - cx)));

        int tlIdx = 0;
        float minSum = pts[0].X + pts[0].Y;
        for (int i = 1; i < 4; i++)
        {
            float s = pts[i].X + pts[i].Y;
            if (s < minSum) { minSum = s; tlIdx = i; }
        }

        tl = pts[tlIdx];
        tr = pts[(tlIdx + 1) % 4];
        br = pts[(tlIdx + 2) % 4];
        bl = pts[(tlIdx + 3) % 4];

        float topW = Distance(tl, tr), botW = Distance(bl, br);
        float leftH = Distance(tl, bl), rightH = Distance(tr, br);
        float minSide = Math.Min(Math.Min(topW, botW), Math.Min(leftH, rightH));
        if (minSide < Math.Min(width, height) * 0.08f) return false;

        float wRatio = Math.Max(topW, botW) / Math.Max(1f, Math.Min(topW, botW));
        float hRatio = Math.Max(leftH, rightH) / Math.Max(1f, Math.Min(leftH, rightH));
        if (wRatio > 1.75f || hRatio > 1.75f) return false;

        float avgW = (topW + botW) * 0.5f;
        float avgH = (leftH + rightH) * 0.5f;
        float aspect = Math.Max(avgW, avgH) / Math.Max(1f, Math.Min(avgW, avgH));
        if (aspect < 1.25f || aspect > 3.5f) return false;

        score = avgW * avgH / (1f + MathF.Abs(aspect - 2.14f));
        return true;
    }

    private static bool TryReconstructWaveQuadFromThree(
        SKPoint p0, SKPoint p1, SKPoint p2, int width, int height,
        out SKPoint tl, out SKPoint tr, out SKPoint br, out SKPoint bl)
    {
        tl = tr = br = bl = default;
        SKPoint[] pts = [p0, p1, p2];
        int rightIdx = -1;
        float bestCos = 0.35f;

        for (int i = 0; i < 3; i++)
        {
            var o = pts[i];
            var u = pts[(i + 1) % 3];
            var v = pts[(i + 2) % 3];
            float ux = u.X - o.X, uy = u.Y - o.Y;
            float vx = v.X - o.X, vy = v.Y - o.Y;
            float lenU = MathF.Sqrt(ux * ux + uy * uy);
            float lenV = MathF.Sqrt(vx * vx + vy * vy);
            if (lenU < Math.Min(width, height) * 0.08f || lenV < Math.Min(width, height) * 0.08f) continue;

            float aspect = Math.Max(lenU, lenV) / Math.Max(1f, Math.Min(lenU, lenV));
            if (aspect < 1.25f || aspect > 3.5f) continue;

            float cos = MathF.Abs((ux * vx + uy * vy) / (lenU * lenV));
            if (cos < bestCos) { bestCos = cos; rightIdx = i; }
        }

        if (rightIdx < 0) return false;
        var corner = pts[rightIdx];
        var adj1 = pts[(rightIdx + 1) % 3];
        var adj2 = pts[(rightIdx + 2) % 3];
        var fourth = new SKPoint(adj1.X + adj2.X - corner.X, adj1.Y + adj2.Y - corner.Y);
        return TryOrderWaveQuad(corner, adj1, adj2, fourth, width, height, out tl, out tr, out br, out bl, out _);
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
                double dx = p.X - cx, dy = p.Y - cy;
                if (dx * dx + dy * dy <= rSq) { matched = i; break; }
            }
            if (matched >= 0)
            {
                var c = clusters[matched];
                clusters[matched] = (c.sumX + p.X, c.sumY + p.Y, c.count + 1);
            }
            else clusters.Add((p.X, p.Y, 1));
        }
        return clusters.OrderByDescending(c => c.count).Select(c => new SKPoint((float)(c.sumX / c.count), (float)(c.sumY / c.count))).ToList();
    }

    private static long[] BuildIntegralImage(byte[] luma, int width, int height)
    {
        int stride = width + 1;
        var integral = new long[(height + 1) * stride];
        for (int y = 0; y < height; y++)
        {
            long rowSum = 0;
            int srcRow = y * width, dstRow = (y + 1) * stride, prevRow = y * stride;
            for (int x = 0; x < width; x++)
            {
                rowSum += luma[srcRow + x];
                integral[dstRow + x + 1] = integral[prevRow + x + 1] + rowSum;
            }
        }
        return integral;
    }

    private static byte[] BuildAdaptiveInkMask(byte[] luma, long[] integral, int width, int height, int radius, bool darkInkOnLight, int minDelta)
    {
        var mask = new byte[width * height];
        int stride = width + 1;
        for (int y = 0; y < height; y++)
        {
            int y1 = Math.Max(0, y - radius), y2 = Math.Min(height - 1, y + radius);
            int row1 = y1 * stride, row2 = (y2 + 1) * stride, lumaRow = y * width;
            for (int x = 0; x < width; x++)
            {
                int x1 = Math.Max(0, x - radius), x2 = Math.Min(width - 1, x + radius);
                int count = (x2 - x1 + 1) * (y2 - y1 + 1);
                long sum = integral[row2 + x2 + 1] - integral[row1 + x2 + 1] - integral[row2 + x1] + integral[row1 + x1];
                int localMean = (int)(sum / count);
                int val = luma[lumaRow + x];
                mask[lumaRow + x] = (darkInkOnLight ? val < localMean - minDelta : val > localMean + minDelta) ? (byte)1 : (byte)0;
            }
        }
        return mask;
    }

    private static float SampleInkDensity(byte[] inkMask, int width, int height, float fx, float fy, int radius)
    {
        int cx = Math.Clamp((int)Math.Round(fx), 0, width - 1);
        int cy = Math.Clamp((int)Math.Round(fy), 0, height - 1);
        int sum = 0, count = 0;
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
        float topX = tl.X + (tr.X - tl.X) * u, topY = tl.Y + (tr.Y - tl.Y) * u;
        float botX = bl.X + (br.X - bl.X) * u, botY = bl.Y + (br.Y - bl.Y) * u;
        return new SKPoint(topX + (botX - topX) * v, topY + (botY - topY) * v);
    }

    private static float Distance(SKPoint a, SKPoint b)
    {
        float dx = a.X - b.X, dy = a.Y - b.Y;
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
