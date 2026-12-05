using System.Buffers.Binary;
using SkiaSharp;

namespace SonoCode.Core.Imaging;

/// <summary>
/// SonoMatrix: Pure-ink 2D optical audio matrix (QR-inspired, zero gray shades)
/// capable of embedding full compressed LPC voice/audio payloads 100% offline.
///
/// Key robustness features for screens, paper, and all skin tones:
/// - 4 QR-style 1:1:3:1:1 corner finder patterns
/// - Exact 3x3 Projective Homography (DLT) for angled camera photos
/// - Adaptive local thresholding via integral image (invariant to skin tone & uneven shadows)
/// - Checkerboard data masking (prevents large solid blobs)
/// - Interleaved Reed-Solomon GF(256) error correction (recovers intact audio despite glare/blur)
/// - Adaptive grid size (48x48 up to 128x128) so short clips stay chunky & easier to tattoo/print
/// </summary>
public static class SonoMatrixCodec
{
    // Ultra-clean grid sizes (32x32 up to 64x64): up to 2x larger modules, far simpler to tattoo & scan
    public static readonly int[] GridSizes = [32, 40, 48, 56, 64];

    private const byte HeaderMagic = 0xA7;
    private const int HeaderBytes = 5; // [0]=Magic, [1]=VersionIdx, [2..3]=PayloadLen(u16), [4]=Crc8
    private const int HeaderCopies = 3;
    private const int HeaderTotalBits = HeaderBytes * 8 * HeaderCopies; // 120 bits

    private const int RsMaxDataPerBlock = 160;
    private const int RsEccPerBlock = 20; // Corrects up to 10 corrupted bytes per block with compact overhead

    // Canonical draw square inside 1080x760 card
    public const float MatrixSizePx = 512f;
    public const float MatrixLeftPx = (1080f - MatrixSizePx) / 2f; // 284
    public const float MatrixTopPx = 178f;

    public static int GetMaxPayloadBytesForGrid(int gridSize)
    {
        int dataCells = CountDataCells(gridSize) - HeaderTotalBits;
        int totalEncodedBytes = dataCells / 8;
        // Conservative inverse of Reed-Solomon interleaved overhead
        int blocks = Math.Max(1, totalEncodedBytes / (RsMaxDataPerBlock + RsEccPerBlock) + 1);
        int maxPayload = totalEncodedBytes - blocks * RsEccPerBlock;
        // Refine exact fit
        while (maxPayload > 0)
        {
            int b = Math.Max(1, (maxPayload + RsMaxDataPerBlock - 1) / RsMaxDataPerBlock);
            if (maxPayload + b * RsEccPerBlock <= totalEncodedBytes)
                return maxPayload;
            maxPayload--;
        }
        return 0;
    }

    public static int MaxSupportedPayloadBytes => GetMaxPayloadBytesForGrid(GridSizes[^1]);

    public static bool[,] EncodeMatrix(byte[] payload, out int gridSize)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (payload.Length == 0 || payload.Length > MaxSupportedPayloadBytes)
            throw new ArgumentOutOfRangeException(nameof(payload), $"El payload ({payload.Length} B) excede la capacidad máxima ({MaxSupportedPayloadBytes} B).");

        var rsEncoded = ReedSolomonCodec.EncodeInterleaved(payload, RsMaxDataPerBlock, RsEccPerBlock);

        int versionIdx = -1;
        for (int v = 0; v < GridSizes.Length; v++)
        {
            int availBytes = (CountDataCells(GridSizes[v]) - HeaderTotalBits) / 8;
            if (rsEncoded.Length <= availBytes)
            {
                versionIdx = v;
                break;
            }
        }

        if (versionIdx < 0)
            throw new InvalidOperationException("El payload codificado con Reed-Solomon no cabe en la matriz máxima.");

        gridSize = GridSizes[versionIdx];
        var matrix = new bool[gridSize, gridSize];

        // 1) Draw 4 QR-style 1:1:3:1:1 finder patterns (7x7) at corners
        StampFinder(matrix, 0, 0);
        StampFinder(matrix, gridSize - 7, 0);
        StampFinder(matrix, 0, gridSize - 7);
        StampFinder(matrix, gridSize - 7, gridSize - 7);

        // 2) Draw timing patterns on row 6 and col 6
        for (int i = 8; i < gridSize - 8; i++)
        {
            bool bit = (i & 1) == 0;
            matrix[i, 6] = bit;
            matrix[6, i] = bit;
        }

        // 3) Build 5-byte header repeated 3 times
        var header = new byte[HeaderBytes];
        header[0] = HeaderMagic;
        header[1] = (byte)versionIdx;
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(2, 2), (ushort)payload.Length);
        header[4] = ComputeCrc8(header.AsSpan(0, 4));

        var allBits = new List<bool>(HeaderTotalBits + rsEncoded.Length * 8);
        for (int copy = 0; copy < HeaderCopies; copy++)
        {
            foreach (byte b in header)
            {
                for (int bit = 7; bit >= 0; bit--)
                    allBits.Add(((b >> bit) & 1) == 1);
            }
        }
        foreach (byte b in rsEncoded)
        {
            for (int bit = 7; bit >= 0; bit--)
                allBits.Add(((b >> bit) & 1) == 1);
        }

        // 4) Place bits into data cells with checkerboard mask (x + y) % 2 == 0
        int bitIdx = 0;
        for (int y = 0; y < gridSize; y++)
        {
            for (int x = 0; x < gridSize; x++)
            {
                if (IsReservedCell(x, y, gridSize))
                    continue;

                bool rawBit = bitIdx < allBits.Count ? allBits[bitIdx] : ((x * 7 + y * 13) & 1) == 0;
                bool maskBit = ((x + y) & 1) == 0;
                matrix[x, y] = rawBit ^ maskBit;
                bitIdx++;
            }
        }

        return matrix;
    }

    public static void DrawMatrixRegion(
        SKCanvas canvas,
        byte[] payload,
        bool inkOnLight,
        SKRect? targetRect = null)
    {
        var matrix = EncodeMatrix(payload, out int n);
        var rect = targetRect ?? new SKRect(MatrixLeftPx, MatrixTopPx, MatrixLeftPx + MatrixSizePx, MatrixTopPx + MatrixSizePx);

        var bgColor = inkOnLight ? SKColors.White : new SKColor(0x0B, 0x10, 0x1B);
        var inkColor = inkOnLight ? new SKColor(0x0A, 0x0A, 0x0A) : new SKColor(0xF8, 0xFA, 0xFC);

        // Quiet zone around the matrix (crucial for finder detection on any background/skin)
        float quietPad = Math.Max(14f, rect.Width * 0.045f);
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
            var outer = new SKRect(rect.Left - quietPad, rect.Top - quietPad, rect.Right + quietPad, rect.Bottom + quietPad);
            canvas.DrawRoundRect(outer, 20f, 20f, bgPaint);
            canvas.DrawRoundRect(outer, 20f, 20f, borderPaint);
        }

        float cellSize = rect.Width / n;
        using var crispPaint = new SKPaint { Color = inkColor, IsAntialias = false };
        using var dotPaint = new SKPaint { Color = inkColor, IsAntialias = true };

        // 1) Draw 4 corner finder patterns with clean modern rounded outer frame & solid core (exact 1:1:3:1:1 cross)
        DrawModernFinder(canvas, rect.Left, rect.Top, cellSize, inkColor, bgColor);
        DrawModernFinder(canvas, rect.Left + (n - 7) * cellSize, rect.Top, cellSize, inkColor, bgColor);
        DrawModernFinder(canvas, rect.Left, rect.Top + (n - 7) * cellSize, cellSize, inkColor, bgColor);
        DrawModernFinder(canvas, rect.Left + (n - 7) * cellSize, rect.Top + (n - 7) * cellSize, cellSize, inkColor, bgColor);

        // 2) Draw data & timing modules as smooth rounded dots/capsules (easier to tattoo, preserves strong center contrast)
        float pad = cellSize * 0.03f;
        float radius = (cellSize - pad * 2f) * 0.38f;

        for (int y = 0; y < n; y++)
        {
            int x = 0;
            while (x < n)
            {
                bool isFinder = (x < 7 && y < 7) || (x >= n - 7 && y < 7) || (x < 7 && y >= n - 7) || (x >= n - 7 && y >= n - 7);
                if (!matrix[x, y] || isFinder)
                {
                    x++;
                    continue;
                }

                // Group consecutive active modules in the same row into one clean rounded capsule
                int runStart = x;
                while (x < n)
                {
                    bool nextIsFinder = (x < 7 && y < 7) || (x >= n - 7 && y < 7) || (x < 7 && y >= n - 7) || (x >= n - 7 && y >= n - 7);
                    if (!matrix[x, y] || nextIsFinder) break;
                    x++;
                }

                float left = rect.Left + runStart * cellSize + pad;
                float right = rect.Left + x * cellSize - pad;
                float top = rect.Top + y * cellSize + pad;
                float bottom = rect.Top + (y + 1) * cellSize - pad;
                canvas.DrawRoundRect(new SKRect(left, top, right, bottom), radius, radius, dotPaint);
            }
        }
    }

    public static bool TryDecode(SKBitmap bitmap, out byte[]? payload, out string? error)
    {
        payload = null;
        error = null;

        if (bitmap is null || bitmap.Width < 160 || bitmap.Height < 160)
        {
            error = "La imagen es demasiado pequeña para contener un SonoMatrix.";
            return false;
        }

        var luma = ToLuminanceBuffer(bitmap, out int width, out int height);
        var integral = BuildIntegralImage(luma, width, height);

        int finderWinRadius = Math.Clamp(Math.Min(width, height) / 15, 12, 56);

        (bool darkInk, int delta)[] passes =
        [
            (true, 14),
            (false, 14),
            (true, 8),
            (false, 8),
            (true, 22),
            (false, 22)
        ];

        foreach (var (darkInk, delta) in passes)
        {
            var inkMask = BuildAdaptiveInkMask(luma, integral, width, height, finderWinRadius, darkInk, delta);
            var clusters = FindFinderClusters(inkMask, width, height);

            if (clusters.Count >= 4)
            {
                int limit = Math.Min(clusters.Count, 12);
                var quads = new List<(SKPoint tl, SKPoint tr, SKPoint br, SKPoint bl, float score)>();

                for (int a = 0; a < limit; a++)
                for (int b = a + 1; b < limit; b++)
                for (int c = b + 1; c < limit; c++)
                for (int d = c + 1; d < limit; d++)
                {
                    if (TryOrderSquareQuad(clusters[a], clusters[b], clusters[c], clusters[d], width, height,
                            out var tl, out var tr, out var br, out var bl, out float score))
                    {
                        quads.Add((tl, tr, br, bl, score));
                    }
                }

                foreach (var q in quads.OrderByDescending(x => x.score))
                {
                    if (TryDecodeQuad(luma, integral, width, height, q.tl, q.tr, q.br, q.bl, darkInk, out payload))
                        return true;
                }
            }

            // 3-corner recovery fallback (like standard QR): if screen glare or skin shadow hides 1 corner,
            // reconstruct the 4th corner from the 3 visible right-angle finder markers!
            if (clusters.Count >= 3)
            {
                int limit3 = Math.Min(clusters.Count, 8);
                for (int a = 0; a < limit3; a++)
                for (int b = a + 1; b < limit3; b++)
                for (int c = b + 1; c < limit3; c++)
                {
                    if (TryReconstructQuadFromThree(clusters[a], clusters[b], clusters[c], width, height,
                            out var tl, out var tr, out var br, out var bl))
                    {
                        if (TryDecodeQuad(luma, integral, width, height, tl, tr, br, bl, darkInk, out payload))
                            return true;
                    }
                }
            }
        }

        error = "No se detectó un código SonoMatrix reconocible. Enfoca los 4 marcadores de esquina con buena nitidez.";
        return false;
    }

    private static bool TryDecodeQuad(
        byte[] luma, long[] integral, int width, int height,
        SKPoint tl, SKPoint tr, SKPoint br, SKPoint bl,
        bool darkInk,
        out byte[]? payload)
    {
        payload = null;

        // Build a fine-grained local adaptive threshold mask tailored to the module size
        float avgSidePx = (Distance(tl, tr) + Distance(tr, br) + Distance(br, bl) + Distance(bl, tl)) * 0.25f;
        if (avgSidePx < 70f)
            return false;

        // Try all 4 rotations of the detected quad
        (SKPoint c0, SKPoint c1, SKPoint c2, SKPoint c3)[] rotations =
        [
            (tl, tr, br, bl), // 0°
            (tr, br, bl, tl), // 90°
            (br, bl, tl, tr), // 180°
            (bl, tl, tr, br)  // 270°
        ];

        // Test each supported grid size (48..128)
        for (int v = 0; v < GridSizes.Length; v++)
        {
            int n = GridSizes[v];
            float modulePx = avgSidePx / (n - 7f);
            if (modulePx < 1.35f)
                continue; // Too small in pixels to resolve this grid size

            int localWin = Math.Clamp((int)Math.Round(modulePx * 4.5f), 4, 28);

            foreach (var (rTL, rTR, rBR, rBL) in rotations)
            {
                if (!TryComputeHomography(
                        new SKPoint(3.5f, 3.5f),
                        new SKPoint(n - 3.5f, 3.5f),
                        new SKPoint(n - 3.5f, n - 3.5f),
                        new SKPoint(3.5f, n - 3.5f),
                        rTL, rTR, rBR, rBL,
                        out var h))
                {
                    continue;
                }

                // Quick check: read 120-bit redundant header (3 copies of 5 bytes)
                if (!TryReadHeader(luma, integral, width, height, n, h, localWin, darkInk,
                        out int versionIdx, out int payloadLen))
                {
                    continue;
                }

                if (versionIdx != v || payloadLen <= 0 || payloadLen > GetMaxPayloadBytesForGrid(n))
                    continue;

                // Header matched with CRC-8! Now read the full RS-encoded data bytes
                int blockCount = Math.Max(1, (payloadLen + RsMaxDataPerBlock - 1) / RsMaxDataPerBlock);
                int rsByteCount = payloadLen + blockCount * RsEccPerBlock;

                var rsBytes = ReadPayloadBytes(luma, integral, width, height, n, h, localWin, darkInk, rsByteCount);
                if (ReedSolomonCodec.TryDecodeInterleaved(rsBytes, payloadLen, out payload, RsMaxDataPerBlock, RsEccPerBlock)
                    && payload is not null)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryReadHeader(
        byte[] luma, long[] integral, int width, int height,
        int gridSize, double[] h, int localWin, bool darkInk,
        out int versionIdx, out int payloadLen)
    {
        versionIdx = -1;
        payloadLen = 0;

        var bits = new bool[HeaderTotalBits];
        int idx = 0;

        for (int y = 0; y < gridSize && idx < HeaderTotalBits; y++)
        {
            for (int x = 0; x < gridSize && idx < HeaderTotalBits; x++)
            {
                if (IsReservedCell(x, y, gridSize))
                    continue;

                bool sampled = SampleModuleBit(luma, integral, width, height, h, x, y, localWin, darkInk);
                bool maskBit = ((x + y) & 1) == 0;
                bits[idx++] = sampled ^ maskBit;
            }
        }

        // Majority vote across the 3 header copies (40 bits each)
        var header = new byte[HeaderBytes];
        for (int b = 0; b < HeaderBytes; b++)
        {
            byte val = 0;
            for (int bit = 0; bit < 8; bit++)
            {
                int bitOffset = b * 8 + bit;
                int votes = (bits[bitOffset] ? 1 : 0)
                          + (bits[bitOffset + 40] ? 1 : 0)
                          + (bits[bitOffset + 80] ? 1 : 0);
                val = (byte)((val << 1) | (votes >= 2 ? 1 : 0));
            }
            header[b] = val;
        }

        if (header[0] != HeaderMagic)
            return false;

        if (ComputeCrc8(header.AsSpan(0, 4)) != header[4])
            return false;

        versionIdx = header[1];
        payloadLen = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(2, 2));
        return true;
    }

    private static byte[] ReadPayloadBytes(
        byte[] luma, long[] integral, int width, int height,
        int gridSize, double[] h, int localWin, bool darkInk,
        int byteCount)
    {
        var result = new byte[byteCount];
        int totalNeededBits = HeaderTotalBits + byteCount * 8;
        int cellIdx = 0;

        for (int y = 0; y < gridSize && cellIdx < totalNeededBits; y++)
        {
            for (int x = 0; x < gridSize && cellIdx < totalNeededBits; x++)
            {
                if (IsReservedCell(x, y, gridSize))
                    continue;

                if (cellIdx >= HeaderTotalBits)
                {
                    bool sampled = SampleModuleBit(luma, integral, width, height, h, x, y, localWin, darkInk);
                    bool maskBit = ((x + y) & 1) == 0;
                    bool bitVal = sampled ^ maskBit;

                    int dataBitIdx = cellIdx - HeaderTotalBits;
                    if (bitVal)
                        result[dataBitIdx >> 3] |= (byte)(1 << (7 - (dataBitIdx & 7)));
                }
                cellIdx++;
            }
        }

        return result;
    }

    private static bool SampleModuleBit(
        byte[] luma, long[] integral, int width, int height,
        double[] h, int col, int row, int localWin, bool darkInk)
    {
        double mx = col + 0.5;
        double my = row + 0.5;
        double w = h[6] * mx + h[7] * my + 1.0;
        double px = (h[0] * mx + h[1] * my + h[2]) / w;
        double py = (h[3] * mx + h[4] * my + h[5]) / w;

        int ix = Math.Clamp((int)Math.Round(px), 0, width - 1);
        int iy = Math.Clamp((int)Math.Round(py), 0, height - 1);

        // Weighted 5-point center sample resists OLED subpixel moiré and skin grain
        double vCenter = SampleBilinear(luma, width, height, px, py);
        double off = 0.35;
        double vRing = 0.25 * (
            SampleBilinear(luma, width, height, px - off, py) +
            SampleBilinear(luma, width, height, px + off, py) +
            SampleBilinear(luma, width, height, px, py - off) +
            SampleBilinear(luma, width, height, px, py + off));
        double val = vCenter * 0.65 + vRing * 0.35;

        // Compare against local neighborhood mean from integral image
        int x1 = Math.Max(0, ix - localWin);
        int x2 = Math.Min(width - 1, ix + localWin);
        int y1 = Math.Max(0, iy - localWin);
        int y2 = Math.Min(height - 1, iy + localWin);
        int stride = width + 1;
        long sum = integral[(y2 + 1) * stride + (x2 + 1)]
                 - integral[y1 * stride + (x2 + 1)]
                 - integral[(y2 + 1) * stride + x1]
                 + integral[y1 * stride + x1];
        double localMean = (double)sum / ((x2 - x1 + 1) * (y2 - y1 + 1));

        return darkInk ? val < localMean : val > localMean;
    }

    private static double SampleBilinear(byte[] luma, int width, int height, double x, double y)
    {
        int x0 = Math.Clamp((int)Math.Floor(x), 0, width - 1);
        int y0 = Math.Clamp((int)Math.Floor(y), 0, height - 1);
        int x1 = Math.Min(width - 1, x0 + 1);
        int y1 = Math.Min(height - 1, y0 + 1);
        double fx = Math.Clamp(x - x0, 0.0, 1.0);
        double fy = Math.Clamp(y - y0, 0.0, 1.0);

        double v00 = luma[y0 * width + x0];
        double v10 = luma[y0 * width + x1];
        double v01 = luma[y1 * width + x0];
        double v11 = luma[y1 * width + x1];

        double top = v00 + (v10 - v00) * fx;
        double bot = v01 + (v11 - v01) * fx;
        return top + (bot - top) * fy;
    }

    /// <summary>
    /// Computes exact 3x3 projective homography (8 DOF) mapping 4 source points to 4 destination points.
    /// </summary>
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
            a[r1, 3] = 0; a[r1, 4] = 0; a[r1, 5] = 0;
            a[r1, 6] = -u * x; a[r1, 7] = -u * y; a[r1, 8] = u;

            int r2 = r1 + 1;
            a[r2, 0] = 0; a[r2, 1] = 0; a[r2, 2] = 0;
            a[r2, 3] = x; a[r2, 4] = y; a[r2, 5] = 1;
            a[r2, 6] = -v * x; a[r2, 7] = -v * y; a[r2, 8] = v;
        }

        // Gaussian elimination with partial pivoting
        for (int col = 0; col < 8; col++)
        {
            int pivot = col;
            double maxVal = Math.Abs(a[col, col]);
            for (int row = col + 1; row < 8; row++)
            {
                double val = Math.Abs(a[row, col]);
                if (val > maxVal)
                {
                    maxVal = val;
                    pivot = row;
                }
            }

            if (maxVal < 1e-10)
                return false;

            if (pivot != col)
            {
                for (int k = col; k < 9; k++)
                    (a[col, k], a[pivot, k]) = (a[pivot, k], a[col, k]);
            }

            double diag = a[col, col];
            for (int k = col; k < 9; k++)
                a[col, k] /= diag;

            for (int row = 0; row < 8; row++)
            {
                if (row == col) continue;
                double factor = a[row, col];
                if (Math.Abs(factor) < 1e-12) continue;
                for (int k = col; k < 9; k++)
                    a[row, k] -= factor * a[col, k];
            }
        }

        for (int i = 0; i < 8; i++)
            h[i] = a[i, 8];

        return true;
    }

    private static void StampFinder(bool[,] matrix, int ox, int oy)
    {
        for (int dy = 0; dy < 7; dy++)
        {
            for (int dx = 0; dx < 7; dx++)
            {
                bool isBorder = dx == 0 || dx == 6 || dy == 0 || dy == 6;
                bool isCore = dx >= 2 && dx <= 4 && dy >= 2 && dy <= 4;
                matrix[ox + dx, oy + dy] = isBorder || isCore;
            }
        }
    }

    private static bool IsReservedCell(int x, int y, int n)
    {
        // 4 corners (8x8 includes 7x7 finder + 1-module quiet separator)
        if (x < 8 && y < 8) return true;
        if (x >= n - 8 && y < 8) return true;
        if (x < 8 && y >= n - 8) return true;
        if (x >= n - 8 && y >= n - 8) return true;

        // Timing row/col
        if (x == 6 || y == 6) return true;

        return false;
    }

    private static int CountDataCells(int n)
    {
        int count = 0;
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
                if (!IsReservedCell(x, y, n))
                    count++;
        return count;
    }

    private static byte ComputeCrc8(ReadOnlySpan<byte> data)
    {
        byte crc = 0xFF;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
                crc = (crc & 0x80) != 0 ? (byte)((crc << 1) ^ 0x31) : (byte)(crc << 1);
        }
        return crc;
    }

    private static List<SKPoint> FindFinderClusters(byte[] inkMask, int width, int height)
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

        if (candidates.Count < 4)
            return [];

        return ClusterPoints(candidates, Math.Max(8f, Math.Min(width, height) * 0.02f));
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

    private static bool TryOrderSquareQuad(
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

        float s0 = Distance(tl, tr);
        float s1 = Distance(tr, br);
        float s2 = Distance(br, bl);
        float s3 = Distance(bl, tl);

        float minSide = Math.Min(Math.Min(s0, s1), Math.Min(s2, s3));
        float maxSide = Math.Max(Math.Max(s0, s1), Math.Max(s2, s3));
        if (minSide < Math.Min(width, height) * 0.12f)
            return false;

        // Perspective-skewed square should still have side ratio < 1.85
        float aspect = maxSide / Math.Max(1f, minSide);
        if (aspect > 1.85f)
            return false;

        // Diagonals should be reasonably balanced
        float d1 = Distance(tl, br);
        float d2 = Distance(tr, bl);
        float diagRatio = Math.Max(d1, d2) / Math.Max(1f, Math.Min(d1, d2));
        if (diagRatio > 1.65f)
            return false;

        float avgSide = (s0 + s1 + s2 + s3) * 0.25f;
        score = avgSide * avgSide / (1f + (aspect - 1f) * 2f);
        return true;
    }

    private static bool TryReconstructQuadFromThree(
        SKPoint p0, SKPoint p1, SKPoint p2,
        int width, int height,
        out SKPoint tl, out SKPoint tr, out SKPoint br, out SKPoint bl)
    {
        tl = tr = br = bl = default;

        // Find the vertex with the angle closest to 90 degrees (dot product ~ 0)
        SKPoint[] pts = [p0, p1, p2];
        int rightIdx = -1;
        float bestCos = 0.35f; // Allow up to ~20 deg perspective skew from 90 deg

        for (int i = 0; i < 3; i++)
        {
            var o = pts[i];
            var u = pts[(i + 1) % 3];
            var v = pts[(i + 2) % 3];

            float ux = u.X - o.X, uy = u.Y - o.Y;
            float vx = v.X - o.X, vy = v.Y - o.Y;
            float lenU = MathF.Sqrt(ux * ux + uy * uy);
            float lenV = MathF.Sqrt(vx * vx + vy * vy);
            if (lenU < Math.Min(width, height) * 0.12f || lenV < Math.Min(width, height) * 0.12f)
                continue;

            float sideRatio = Math.Max(lenU, lenV) / Math.Max(1f, Math.Min(lenU, lenV));
            if (sideRatio > 1.55f)
                continue;

            float cos = MathF.Abs((ux * vx + uy * vy) / (lenU * lenV));
            if (cos < bestCos)
            {
                bestCos = cos;
                rightIdx = i;
            }
        }

        if (rightIdx < 0)
            return false;

        var corner = pts[rightIdx];
        var adj1 = pts[(rightIdx + 1) % 3];
        var adj2 = pts[(rightIdx + 2) % 3];
        var fourth = new SKPoint(adj1.X + adj2.X - corner.X, adj1.Y + adj2.Y - corner.Y);

        return TryOrderSquareQuad(corner, adj1, adj2, fourth, width, height, out tl, out tr, out br, out bl, out _);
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

    private static void DrawModernFinder(SKCanvas canvas, float left, float top, float cellSize, SKColor inkColor, SKColor bgColor)
    {
        float size7 = cellSize * 7f;
        float size5 = cellSize * 5f;
        float size3 = cellSize * 3f;

        using var ink = new SKPaint { Color = inkColor, IsAntialias = true };
        using var bg = new SKPaint { Color = bgColor, IsAntialias = true };

        // Subtle rounded outer ring + inner core: keeps exact 1:1:3:1:1 proportions through center while looking sleek & tattoo-friendly
        canvas.DrawRoundRect(new SKRect(left, top, left + size7, top + size7), cellSize * 0.9f, cellSize * 0.9f, ink);
        canvas.DrawRoundRect(new SKRect(left + cellSize, top + cellSize, left + cellSize + size5, top + cellSize + size5), cellSize * 0.55f, cellSize * 0.55f, bg);
        canvas.DrawRoundRect(new SKRect(left + cellSize * 2f, top + cellSize * 2f, left + cellSize * 2f + size3, top + cellSize * 2f + size3), cellSize * 0.45f, cellSize * 0.45f, ink);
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
