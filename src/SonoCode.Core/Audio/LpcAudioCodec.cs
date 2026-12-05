using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using SonoCode.Core.Models;

namespace SonoCode.Core.Audio;

/// <summary>
/// MELP-Lite / LPC-10 Natural Audio Codec (~1,200–1,600 bps) designed to embed
/// intelligible, natural-sounding speech and recognizable audio 100% inside a 2D optical code.
///
/// Key anti-robotic upgrades (v2):
/// - LPC Order 10 (5 vocal formants) quantized in Log Area Ratios (LAR)
/// - 2-bit graduated voicing strength (unvoiced / soft mixed / strong mixed / pure voiced)
/// - Median pitch tracking filter (eliminates robotic octave-jump glitches)
/// - Smooth Rosenberg glottal pulse excitation + band-mixed breathiness (no harsh Dirac buzz)
/// - G.729-style perceptual formant post-filter (cleans inter-formant noise)
/// </summary>
public static class LpcAudioCodec
{
    public const int TargetSampleRate = 8000;
    public const int OutputWavSampleRate = 16000;
    public const int LpcOrderV1 = 8;
    public const int LpcOrderV2 = 10;
    public const int BitsPerFrameV1 = 36;
    public const int BitsPerFrameV2 = 40; // 2 voicing + 6 pitch + 5 gain + 27 LAR (4,4,3,3,3,2,2,2,2,2)

    private const byte MagicByte = 0x53; // 'S'
    private const byte CodecVersionV1 = 1;
    private const byte CodecVersionV2 = 2;
    private const byte CodecVersionV3 = 3; // Channel-transposed temporal delta + Deflate entropy coding
    private const byte CodecVersionV4 = 4; // Adaptive K-Means++ Spectral Codebook VQ + Delta + Deflate
    private const double PreEmphasis = 0.92;

    private const double MinPitchHz = 75.0;
    private const double MaxPitchHz = 500.0;

    // V1 (order 8) tables for backward compatibility
    private static readonly int[] LarBitsV1 = [4, 4, 3, 3, 3, 3, 2, 2];
    private static readonly double[] LarMaxAbsV1 = [3.2, 2.8, 2.2, 2.0, 1.8, 1.6, 1.4, 1.2];

    // V2 (order 10) tables: 4+4+3+3+3+2+2+2+2+2 = 27 bits
    private static readonly int[] LarBitsV2 = [4, 4, 3, 3, 3, 2, 2, 2, 2, 2];
    private static readonly double[] LarMaxAbsV2 = [3.4, 3.0, 2.4, 2.1, 1.9, 1.7, 1.5, 1.35, 1.2, 1.05];

    private const double GainRangeDb = 54.0;

    /// <summary>
    /// Compresses mono PCM audio into an ultra-compact MELP-Lite (v3) binary stream using
    /// channel-transposed temporal delta coding + Deflate entropy compression so the resulting
    /// 2D SonoMatrix is far less dense (larger modules, easier to tattoo and scan) without losing quality.
    /// </summary>
    public static byte[] Encode(float[] pcmMono, int sampleRate, int durationMs, int maxBytes = 920)
    {
        ArgumentNullException.ThrowIfNull(pcmMono);
        if (pcmMono.Length == 0)
            throw new ArgumentException("PCM vacío.", nameof(pcmMono));

        // 1) Resample to 8 kHz mono, remove DC offset, and high-pass filter at 70 Hz
        //    (removes phone mic handling rumble & wind that corrupt LPC formants and pitch)
        var pcm8k = ResampleTo8kHz(pcmMono, sampleRate);
        RemoveDcOffset(pcm8k);
        ApplyHighPass70Hz(pcm8k);

        var preEmph = new double[pcm8k.Length];
        preEmph[0] = pcm8k[0];
        for (int i = 1; i < pcm8k.Length; i++)
            preEmph[i] = pcm8k[i] - PreEmphasis * pcm8k[i - 1];

        double actualDurationMs = Math.Max(250.0, pcm8k.Length * 1000.0 / TargetSampleRate);

        // Start at 24 ms/frame (~41 fps) with K-Means++ Spectral Codebook VQ (v4),
        // or 40 ms when targeting ultra-compact budgets (e.g. 115B SonoWave) for faster convergence.
        int frameMs = maxBytes <= 140 ? 40 : 24;
        int codebookK = maxBytes <= 140 ? 16 : 32;
        byte[]? bestPayload = null;

        for (int attempt = 0; attempt < 12; attempt++)
        {
            var frames = AnalyzeFrames(pcm8k, preEmph, frameMs, out double globalMaxGain);
            var v3Candidate = PackBestVersion(frames, globalMaxGain, frameMs, durationMs);
            var v4Candidate = PackCodebookVqV4(frames, globalMaxGain, frameMs, durationMs, codebookK);

            var candidate = v4Candidate.Length <= v3Candidate.Length ? v4Candidate : v3Candidate;
            if (bestPayload is null || candidate.Length < bestPayload.Length)
                bestPayload = candidate;

            if (candidate.Length <= maxBytes)
                return candidate;

            if (frameMs >= 250 && codebookK <= 4)
                break;

            // Progressively reduce codebook size and widen frameMs until guaranteed fit
            if (codebookK > 4)
                codebookK = Math.Max(4, codebookK - (codebookK > 12 ? 6 : 4));

            if (frameMs < 250)
            {
                double ratio = (double)candidate.Length / Math.Max(16, maxBytes - 10);
                int nextFrameMs = (int)Math.Ceiling(frameMs * Math.Max(1.22, ratio * 1.12));
                int minNext = Math.Min(frameMs + 6, 250);
                frameMs = Math.Clamp(nextFrameMs, minNext, 250);
            }
        }

        // Absolute safety net: progressively shrink frame count at 250ms/K=4 if extreme noise still exceeds maxBytes
        if (bestPayload is not null && bestPayload.Length > maxBytes)
        {
            var emergencyFrames = AnalyzeFrames(pcm8k, preEmph, 250, out double gMax);
            int keep = emergencyFrames.Length;
            while (keep >= 4)
            {
                var sliced = keep == emergencyFrames.Length ? emergencyFrames : emergencyFrames[..keep];
                var cand = PackCodebookVqV4(sliced, gMax, 250, durationMs, Math.Min(4, keep));
                bestPayload = cand;
                if (cand.Length <= maxBytes)
                    break;
                keep = Math.Max(4, (int)(keep * 0.8));
            }
        }

        return bestPayload!;
    }

    private static LpcFrame[] AnalyzeFrames(double[] pcm8k, double[] preEmph, int frameMs, out double globalMaxGain)
    {
        int frameStep = Math.Max(1, TargetSampleRate * frameMs / 1000);
        int analysisLen = Math.Max(240, frameStep + 80); // >= 30 ms analysis window
        int frameCount = Math.Max(1, (int)Math.Ceiling((double)pcm8k.Length / frameStep));

        var frames = new LpcFrame[frameCount];
        globalMaxGain = 1e-6;
        var window = new double[analysisLen];
        for (int i = 0; i < analysisLen; i++)
            window[i] = 0.54 - 0.46 * Math.Cos(2.0 * Math.PI * i / (analysisLen - 1));

        var windowed = new double[analysisLen];
        var rawWindow = new double[analysisLen];

        for (int f = 0; f < frameCount; f++)
        {
            int center = f * frameStep + frameStep / 2;
            int start = center - analysisLen / 2;

            double energyRaw = 0.0;
            for (int i = 0; i < analysisLen; i++)
            {
                int idx = start + i;
                double sPre = (idx >= 0 && idx < preEmph.Length) ? preEmph[idx] : 0.0;
                double sRaw = (idx >= 0 && idx < pcm8k.Length) ? pcm8k[idx] : 0.0;
                windowed[i] = sPre * window[i];
                rawWindow[i] = sRaw * window[i];
                energyRaw += rawWindow[i] * rawWindow[i];
            }

            var r = new double[LpcOrderV2 + 1];
            for (int lag = 0; lag <= LpcOrderV2; lag++)
            {
                double sum = 0.0;
                for (int i = 0; i < analysisLen - lag; i++)
                    sum += windowed[i] * windowed[i + lag];
                double bwExpand = Math.Exp(-0.5 * Math.Pow(2.0 * Math.PI * 55.0 * lag / TargetSampleRate, 2));
                r[lag] = sum * bwExpand;
            }

            r[0] = Math.Max(r[0], 1e-9) * 1.0003;

            var k = new double[LpcOrderV2];
            double predError = LevinsonDurbin(r, LpcOrderV2, k, out _);
            double rmsGain = Math.Sqrt(Math.Max(0.0, predError) / analysisLen);
            if (rmsGain > globalMaxGain)
                globalMaxGain = rmsGain;

            DetectPitchAndVoicing(rawWindow, energyRaw, out int voicingLevel, out double pitchHz);

            var lars = new double[LpcOrderV2];
            for (int i = 0; i < LpcOrderV2; i++)
            {
                double kc = Math.Clamp(k[i], -0.96, 0.96);
                lars[i] = Math.Log((1.0 + kc) / (1.0 - kc));
            }

            frames[f] = new LpcFrame(voicingLevel, pitchHz, rmsGain, lars);
        }

        // 3-point median filter on pitch to kill robotic octave-jump glitches
        if (frameCount >= 3)
        {
            var rawPitches = frames.Select(x => x.PitchHz).ToArray();
            for (int f = 1; f < frameCount - 1; f++)
            {
                if (frames[f].VoicingLevel == 0) continue;
                double a = rawPitches[f - 1], b = rawPitches[f], c = rawPitches[f + 1];
                double med = Math.Max(Math.Min(a, b), Math.Min(Math.Max(a, b), c));
                frames[f] = frames[f] with { PitchHz = med };
            }
        }

        return frames;
    }

    private static byte[] PackBestVersion(LpcFrame[] frames, double globalMaxGain, int frameMs, int durationMs)
    {
        int frameCount = frames.Length;
        double logPitchSpan = Math.Log(MaxPitchHz / MinPitchHz);
        ushort durEnc = (ushort)Math.Clamp((int)Math.Round(durationMs / 10.0), 1, 9000);

        // Quantize all parameters once
        var voicingQ = new byte[frameCount];
        var pitchQ = new byte[frameCount];
        var gainQ = new byte[frameCount];
        var larQ = new byte[LpcOrderV2][];
        for (int i = 0; i < LpcOrderV2; i++) larQ[i] = new byte[frameCount];

        for (int f = 0; f < frameCount; f++)
        {
            var fr = frames[f];
            double dbRel = 20.0 * Math.Log10(Math.Max(1e-7, fr.Gain) / globalMaxGain);
            double normGain = Math.Clamp((dbRel + GainRangeDb) / GainRangeDb, 0.0, 1.0);
            int gq = fr.Gain < globalMaxGain * 0.004 ? 0 : Math.Clamp((int)Math.Round(normGain * 31.0), 1, 31);
            gainQ[f] = (byte)gq;

            // Dead-zone / silence freezing: silent pauses emit zero deltas across all channels -> compresses to ~0 bits
            if (gq == 0 && f > 0)
            {
                voicingQ[f] = voicingQ[f - 1];
                pitchQ[f] = pitchQ[f - 1];
                for (int i = 0; i < LpcOrderV2; i++)
                    larQ[i][f] = larQ[i][f - 1];
                continue;
            }

            voicingQ[f] = (byte)Math.Clamp(fr.VoicingLevel, 0, 3);

            if (fr.VoicingLevel > 0)
            {
                double normP = Math.Log(Math.Clamp(fr.PitchHz, MinPitchHz, MaxPitchHz) / MinPitchHz) / logPitchSpan;
                int pq = Math.Clamp((int)Math.Round(normP * 63.0), 0, 63);
                // Slight pitch dead-zone (±1) removes micro-jitter noise from entropy stream
                if (f > 0 && Math.Abs(pq - pitchQ[f - 1]) <= 1)
                    pq = pitchQ[f - 1];
                pitchQ[f] = (byte)pq;
            }
            else
            {
                // Unvoiced frame: freeze pitch to previous value so delta == 0 (free in Deflate!)
                pitchQ[f] = f > 0 ? pitchQ[f - 1] : (byte)0;
            }

            for (int i = 0; i < LpcOrderV2; i++)
            {
                int bits = LarBitsV2[i];
                int maxVal = (1 << bits) - 1;
                double normLar = Math.Clamp((fr.Lars[i] + LarMaxAbsV2[i]) / (2.0 * LarMaxAbsV2[i]), 0.0, 1.0);
                int q = Math.Clamp((int)Math.Round(normLar * maxVal), 0, maxVal);

                // Perceptual dead-zone on upper formants (LAR[4..9]): ignore ±1 noise for massive Deflate savings
                if (f > 0 && i >= 4 && Math.Abs(q - larQ[i][f - 1]) <= 1)
                    q = larQ[i][f - 1];

                larQ[i][f] = (byte)q;
            }
        }

        // Build V3: channel-transposed temporal delta coding + Deflate(SmallestSize)
        var transposed = new byte[(3 + LpcOrderV2) * frameCount];
        int pos = 0;
        WriteDeltaChannel(voicingQ, transposed, ref pos);
        WriteDeltaChannel(pitchQ, transposed, ref pos);
        WriteDeltaChannel(gainQ, transposed, ref pos);
        for (int i = 0; i < LpcOrderV2; i++)
            WriteDeltaChannel(larQ[i], transposed, ref pos);

        byte[] compressed;
        using (var ms = new MemoryStream())
        {
            using (var ds = new DeflateStream(ms, CompressionLevel.SmallestSize, leaveOpen: true))
                ds.Write(transposed, 0, transposed.Length);
            compressed = ms.ToArray();
        }

        int v3Len = 7 + compressed.Length;
        int v2Len = 7 + (frameCount * BitsPerFrameV2 + 7) / 8;

        if (v3Len < v2Len)
        {
            var v3 = new byte[v3Len];
            v3[0] = MagicByte;
            v3[1] = CodecVersionV3;
            v3[2] = (byte)frameMs;
            BinaryPrimitives.WriteUInt16LittleEndian(v3.AsSpan(3, 2), (ushort)frameCount);
            BinaryPrimitives.WriteUInt16LittleEndian(v3.AsSpan(5, 2), durEnc);
            Buffer.BlockCopy(compressed, 0, v3, 7, compressed.Length);
            return v3;
        }

        // Fallback to raw V2 if compression did not shrink very tiny clips
        var v2 = new byte[v2Len];
        v2[0] = MagicByte;
        v2[1] = CodecVersionV2;
        v2[2] = (byte)frameMs;
        BinaryPrimitives.WriteUInt16LittleEndian(v2.AsSpan(3, 2), (ushort)frameCount);
        BinaryPrimitives.WriteUInt16LittleEndian(v2.AsSpan(5, 2), durEnc);

        int bitPos = 7 * 8;
        for (int f = 0; f < frameCount; f++)
        {
            WriteBits(v2, ref bitPos, voicingQ[f], 2);
            WriteBits(v2, ref bitPos, pitchQ[f], 6);
            WriteBits(v2, ref bitPos, gainQ[f], 5);
            for (int i = 0; i < LpcOrderV2; i++)
                WriteBits(v2, ref bitPos, larQ[i][f], LarBitsV2[i]);
        }

        return v2;
    }

    private static byte[] PackCodebookVqV4(LpcFrame[] frames, double globalMaxGain, int frameMs, int durationMs, int requestedK)
    {
        int frameCount = frames.Length;
        double logPitchSpan = Math.Log(MaxPitchHz / MinPitchHz);
        ushort durEnc = (ushort)Math.Clamp((int)Math.Round(durationMs / 10.0), 1, 9000);

        // 1) Quantize voicing, pitch, gain and collect normalized LAR vectors for K-Means++
        var voicingQ = new byte[frameCount];
        var pitchQ = new byte[frameCount];
        var gainQ = new byte[frameCount];
        var larVectors = new double[frameCount][];

        for (int f = 0; f < frameCount; f++)
        {
            var fr = frames[f];
            double dbRel = 20.0 * Math.Log10(Math.Max(1e-7, fr.Gain) / globalMaxGain);
            double normGain = Math.Clamp((dbRel + GainRangeDb) / GainRangeDb, 0.0, 1.0);
            int gq = fr.Gain < globalMaxGain * 0.004 ? 0 : Math.Clamp((int)Math.Round(normGain * 31.0), 1, 31);
            gainQ[f] = (byte)gq;

            if (gq == 0 && f > 0)
            {
                voicingQ[f] = voicingQ[f - 1];
                pitchQ[f] = pitchQ[f - 1];
            }
            else
            {
                voicingQ[f] = (byte)Math.Clamp(fr.VoicingLevel, 0, 3);
                if (fr.VoicingLevel > 0)
                {
                    double normP = Math.Log(Math.Clamp(fr.PitchHz, MinPitchHz, MaxPitchHz) / MinPitchHz) / logPitchSpan;
                    int pq = Math.Clamp((int)Math.Round(normP * 63.0), 0, 63);
                    if (f > 0 && Math.Abs(pq - pitchQ[f - 1]) <= 1)
                        pq = pitchQ[f - 1];
                    pitchQ[f] = (byte)pq;
                }
                else
                {
                    pitchQ[f] = f > 0 ? pitchQ[f - 1] : (byte)0;
                }
            }

            // Normalize LAR vector to [-1, 1] per dimension for balanced perceptual K-Means distance
            var vec = new double[LpcOrderV2];
            for (int i = 0; i < LpcOrderV2; i++)
                vec[i] = Math.Clamp(fr.Lars[i] / LarMaxAbsV2[i], -1.0, 1.0);
            larVectors[f] = vec;
        }

        // 2) Run deterministic K-Means++ in 10D LAR space to discover the clip's own spectral phoneme dictionary
        int k = Math.Clamp(Math.Min(requestedK, frameCount), 2, 32);
        var centroids = BuildKMeansCodebook(larVectors, gainQ, k, out var assignments);

        // Sort centroids by LAR[0] so adjacent phoneme indices have smooth deltas
        var orderIdx = Enumerable.Range(0, k).OrderBy(idx => centroids[idx][0]).ToArray();
        var invMap = new byte[k];
        var sortedCentroids = new double[k][];
        for (int i = 0; i < k; i++)
        {
            sortedCentroids[i] = centroids[orderIdx[i]];
            invMap[orderIdx[i]] = (byte)i;
        }

        var cbIndex = new byte[frameCount];
        for (int f = 0; f < frameCount; f++)
        {
            if (gainQ[f] == 0 && f > 0)
                cbIndex[f] = cbIndex[f - 1]; // Freeze phoneme during silence -> delta == 0
            else
                cbIndex[f] = invMap[assignments[f]];
        }

        // 3) Pack codebook (transposed by dimension) + 4 frame channels (delta-coded) -> Deflate
        var raw = new byte[k * LpcOrderV2 + 4 * frameCount];
        int pos = 0;
        for (int d = 0; d < LpcOrderV2; d++)
        {
            int maxVal = (1 << LarBitsV2[d]) - 1;
            byte prev = 0;
            for (int c = 0; c < k; c++)
            {
                double norm01 = (sortedCentroids[c][d] + 1.0) * 0.5;
                byte q = (byte)Math.Clamp((int)Math.Round(norm01 * maxVal), 0, maxVal);
                raw[pos++] = (byte)(q - prev);
                prev = q;
            }
        }

        WriteDeltaChannel(cbIndex, raw, ref pos);
        WriteDeltaChannel(voicingQ, raw, ref pos);
        WriteDeltaChannel(pitchQ, raw, ref pos);
        WriteDeltaChannel(gainQ, raw, ref pos);

        byte[] compressed;
        using (var ms = new MemoryStream())
        {
            using (var ds = new DeflateStream(ms, CompressionLevel.SmallestSize, leaveOpen: true))
                ds.Write(raw, 0, raw.Length);
            compressed = ms.ToArray();
        }

        var output = new byte[8 + compressed.Length];
        output[0] = MagicByte;
        output[1] = CodecVersionV4;
        output[2] = (byte)frameMs;
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(3, 2), (ushort)frameCount);
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(5, 2), durEnc);
        output[7] = (byte)k;
        Buffer.BlockCopy(compressed, 0, output, 8, compressed.Length);
        return output;
    }

    private static double[][] BuildKMeansCodebook(double[][] vectors, byte[] gainQ, int k, out int[] assignments)
    {
        int n = vectors.Length;
        int dim = LpcOrderV2;
        assignments = new int[n];
        var centroids = new double[k][];

        // Perceptual dimension weights: lower formants (LAR 0..3) carry the most vocal intelligibility
        double[] weights = [2.2, 2.0, 1.6, 1.4, 1.1, 0.9, 0.75, 0.65, 0.55, 0.45];

        // K-Means++ deterministic farthest-point initialization
        int firstIdx = 0;
        for (int i = 0; i < n; i++)
        {
            if (gainQ[i] > 0) { firstIdx = i; break; }
        }
        centroids[0] = (double[])vectors[firstIdx].Clone();

        var minDistSq = new double[n];
        Array.Fill(minDistSq, double.MaxValue);

        for (int c = 1; c < k; c++)
        {
            int farthestIdx = 0;
            double farthestDist = -1.0;

            for (int i = 0; i < n; i++)
            {
                double d = WeightedDistSq(vectors[i], centroids[c - 1], weights);
                if (d < minDistSq[i]) minDistSq[i] = d;

                // Prioritize active (non-silent) frames when choosing centroids
                double score = gainQ[i] > 0 ? minDistSq[i] : minDistSq[i] * 0.05;
                if (score > farthestDist)
                {
                    farthestDist = score;
                    farthestIdx = i;
                }
            }

            centroids[c] = (double[])vectors[farthestIdx].Clone();
        }

        // Lloyd's refinement iterations (10 iterations converges cleanly in < 2 ms)
        var sums = new double[k][];
        var counts = new double[k];
        for (int c = 0; c < k; c++) sums[c] = new double[dim];

        for (int iter = 0; iter < 10; iter++)
        {
            for (int c = 0; c < k; c++)
            {
                Array.Clear(sums[c], 0, dim);
                counts[c] = 0.0;
            }

            bool changed = false;
            for (int i = 0; i < n; i++)
            {
                int bestC = 0;
                double bestD = double.MaxValue;
                for (int c = 0; c < k; c++)
                {
                    double d = WeightedDistSq(vectors[i], centroids[c], weights);
                    if (d < bestD) { bestD = d; bestC = c; }
                }

                if (assignments[i] != bestC)
                {
                    assignments[i] = bestC;
                    changed = true;
                }

                double wFrame = gainQ[i] > 0 ? 1.0 : 0.1;
                counts[bestC] += wFrame;
                for (int d = 0; d < dim; d++)
                    sums[bestC][d] += vectors[i][d] * wFrame;
            }

            for (int c = 0; c < k; c++)
            {
                if (counts[c] > 1e-6)
                {
                    for (int d = 0; d < dim; d++)
                        centroids[c][d] = sums[c][d] / counts[c];
                }
            }

            if (!changed) break;
        }

        return centroids;
    }

    private static double WeightedDistSq(double[] a, double[] b, double[] weights)
    {
        double sum = 0.0;
        for (int i = 0; i < a.Length; i++)
        {
            double diff = a[i] - b[i];
            sum += diff * diff * weights[i];
        }
        return sum;
    }

    private static void WriteDeltaChannel(byte[] src, byte[] dst, ref int pos)
    {
        byte prev = 0;
        for (int i = 0; i < src.Length; i++)
        {
            dst[pos++] = (byte)(src[i] - prev);
            prev = src[i];
        }
    }

    private static byte[] ReadDeltaChannel(byte[] src, int count, ref int pos)
    {
        var dst = new byte[count];
        byte prev = 0;
        for (int i = 0; i < count; i++)
        {
            byte val = (byte)(prev + src[pos++]);
            dst[i] = val;
            prev = val;
        }
        return dst;
    }

    /// <summary>
    /// Decodes an LPC v1 or MELP-Lite v2 binary payload back into natural 16-bit PCM WAV bytes.
    /// </summary>
    public static bool TryDecodeToWav(byte[] lpcBytes, out byte[]? wavBytes, out int durationMs)
    {
        wavBytes = null;
        durationMs = 0;

        if (lpcBytes is null || lpcBytes.Length < 10)
            return false;

        if (lpcBytes[0] != MagicByte)
            return false;

        byte version = lpcBytes[1];
        if (version != CodecVersionV1 && version != CodecVersionV2 && version != CodecVersionV3 && version != CodecVersionV4)
            return false;

        int order = version == CodecVersionV1 ? LpcOrderV1 : LpcOrderV2;
        int bitsPerFrame = version == CodecVersionV1 ? BitsPerFrameV1 : BitsPerFrameV2;
        int[] larBits = version == CodecVersionV1 ? LarBitsV1 : LarBitsV2;
        double[] larMaxAbs = version == CodecVersionV1 ? LarMaxAbsV1 : LarMaxAbsV2;

        int frameMs = lpcBytes[2];
        int frameCount = BinaryPrimitives.ReadUInt16LittleEndian(lpcBytes.AsSpan(3, 2));
        int encodedDurationMs = BinaryPrimitives.ReadUInt16LittleEndian(lpcBytes.AsSpan(5, 2)) * 10;
        if (frameMs < 15 || frameMs > 250 || frameCount < 1 || frameCount > 4500)
            return false;

        // Unpack frames (V4 K-Means VQ, V3 deflated channel-delta, or V1/V2 raw bit-packed)
        var frames = new LpcFrame[frameCount];
        double logPitchSpan = Math.Log(MaxPitchHz / MinPitchHz);

        if (version == CodecVersionV4)
        {
            if (lpcBytes.Length < 10) return false;
            int k = lpcBytes[7];
            if (k < 2 || k > 32) return false;

            byte[] raw;
            try
            {
                using var inputMs = new MemoryStream(lpcBytes, 8, lpcBytes.Length - 8);
                using var ds = new DeflateStream(inputMs, CompressionMode.Decompress);
                using var outMs = new MemoryStream();
                ds.CopyTo(outMs);
                raw = outMs.ToArray();
            }
            catch
            {
                return false;
            }

            int expectedLen = k * LpcOrderV2 + 4 * frameCount;
            if (raw.Length < expectedLen)
                return false;

            int pos = 0;
            var codebook = new double[k][];
            for (int c = 0; c < k; c++) codebook[c] = new double[order];

            for (int d = 0; d < order; d++)
            {
                int maxVal = (1 << larBits[d]) - 1;
                var dimQ = ReadDeltaChannel(raw, k, ref pos);
                for (int c = 0; c < k; c++)
                {
                    int q = Math.Clamp((int)dimQ[c], 0, maxVal);
                    codebook[c][d] = ((double)q / maxVal) * (2.0 * larMaxAbs[d]) - larMaxAbs[d];
                }
            }

            var cbIndex = ReadDeltaChannel(raw, frameCount, ref pos);
            var voicingQ = ReadDeltaChannel(raw, frameCount, ref pos);
            var pitchQ = ReadDeltaChannel(raw, frameCount, ref pos);
            var gainQ = ReadDeltaChannel(raw, frameCount, ref pos);

            for (int f = 0; f < frameCount; f++)
            {
                int ci = Math.Clamp((int)cbIndex[f], 0, k - 1);
                int v = Math.Clamp((int)voicingQ[f], 0, 3);
                double pitchHz = MinPitchHz * Math.Exp((Math.Clamp((int)pitchQ[f], 0, 63) / 63.0) * logPitchSpan);
                int gq = Math.Clamp((int)gainQ[f], 0, 31);
                double gain = gq == 0 ? 0.0 : Math.Pow(10.0, ((gq / 31.0) * GainRangeDb - GainRangeDb) / 20.0);

                frames[f] = new LpcFrame(v, pitchHz, gain, codebook[ci]);
            }
        }
        else if (version == CodecVersionV3)
        {
            byte[] transposed;
            try
            {
                using var inputMs = new MemoryStream(lpcBytes, 7, lpcBytes.Length - 7);
                using var ds = new DeflateStream(inputMs, CompressionMode.Decompress);
                using var outMs = new MemoryStream();
                ds.CopyTo(outMs);
                transposed = outMs.ToArray();
            }
            catch
            {
                return false;
            }

            int expectedLen = (3 + LpcOrderV2) * frameCount;
            if (transposed.Length < expectedLen)
                return false;

            int pos = 0;
            var voicingQ = ReadDeltaChannel(transposed, frameCount, ref pos);
            var pitchQ = ReadDeltaChannel(transposed, frameCount, ref pos);
            var gainQ = ReadDeltaChannel(transposed, frameCount, ref pos);
            var larQ = new byte[LpcOrderV2][];
            for (int i = 0; i < LpcOrderV2; i++)
                larQ[i] = ReadDeltaChannel(transposed, frameCount, ref pos);

            for (int f = 0; f < frameCount; f++)
            {
                int v = Math.Clamp((int)voicingQ[f], 0, 3);
                double pitchHz = MinPitchHz * Math.Exp((Math.Clamp((int)pitchQ[f], 0, 63) / 63.0) * logPitchSpan);
                int gq = Math.Clamp((int)gainQ[f], 0, 31);
                double gain = gq == 0 ? 0.0 : Math.Pow(10.0, ((gq / 31.0) * GainRangeDb - GainRangeDb) / 20.0);

                var lars = new double[order];
                for (int i = 0; i < order; i++)
                {
                    int maxVal = (1 << larBits[i]) - 1;
                    int q = Math.Clamp(larQ[i][f], 0, maxVal);
                    lars[i] = ((double)q / maxVal) * (2.0 * larMaxAbs[i]) - larMaxAbs[i];
                }

                frames[f] = new LpcFrame(v, pitchHz, gain, lars);
            }
        }
        else
        {
            int requiredBytes = 7 + (frameCount * bitsPerFrame + 7) / 8;
            if (lpcBytes.Length < requiredBytes)
                return false;

            int bitPos = 7 * 8;
            for (int f = 0; f < frameCount; f++)
            {
                int voicingLevel = version == CodecVersionV2
                    ? ReadBits(lpcBytes, ref bitPos, 2)
                    : (ReadBits(lpcBytes, ref bitPos, 1) == 1 ? 3 : 0);

                int pitchQ = ReadBits(lpcBytes, ref bitPos, 6);
                int gainQ = ReadBits(lpcBytes, ref bitPos, 5);

                double pitchHz = MinPitchHz * Math.Exp((pitchQ / 63.0) * logPitchSpan);
                double gain = gainQ == 0
                    ? 0.0
                    : Math.Pow(10.0, ((gainQ / 31.0) * GainRangeDb - GainRangeDb) / 20.0);

                var lars = new double[order];
                for (int i = 0; i < order; i++)
                {
                    int bits = larBits[i];
                    int maxVal = (1 << bits) - 1;
                    int q = ReadBits(lpcBytes, ref bitPos, bits);
                    lars[i] = ((double)q / maxVal) * (2.0 * larMaxAbs[i]) - larMaxAbs[i];
                }

                frames[f] = new LpcFrame(voicingLevel, pitchHz, gain, lars);
            }
        }

        // Synthesize 8 kHz audio with Rosenberg glottal pulse + mixed voicing + G.729-style formant post-filter
        int frameStep = Math.Max(1, TargetSampleRate * frameMs / 1000);
        int totalSamples8k = frameCount * frameStep;
        durationMs = encodedDurationMs > 0
            ? Math.Clamp(encodedDurationMs, 500, SonoCodeConstants.MaxDurationMs)
            : Math.Clamp((int)Math.Round(totalSamples8k * 1000.0 / TargetSampleRate), 500, SonoCodeConstants.MaxDurationMs);

        var synth8k = new double[totalSamples8k];
        var lpcMem = new double[order];
        var postNumMem = new double[order];
        var postDenMem = new double[order];

        var prevLars = new double[order];
        Array.Copy(frames[0].Lars, prevLars, order);
        double prevGain = frames[0].Gain;
        double prevPitch = frames[0].PitchHz;
        double prevVoicing = VoicingRatio(frames[0].VoicingLevel);

        double pitchPhase = 0.0;
        double deEmphState = 0.0;
        double tiltPrev = 0.0;
        double noiseLpState = 0.0;
        var rng = new Random(1337);

        var interpLars = new double[order];
        var a = new double[order + 1];
        var aPostNum = new double[order + 1];
        var aPostDen = new double[order + 1];

        const int SubFrameCount = 4;
        const double GammaNum = 0.62; // G.729 formant post-filter numerator
        const double GammaDen = 0.78; // G.729 formant post-filter denominator

        for (int f = 0; f < frameCount; f++)
        {
            var cur = frames[f];
            double curVoicing = VoicingRatio(cur.VoicingLevel);
            int frameStart = f * frameStep;

            for (int sf = 0; sf < SubFrameCount; sf++)
            {
                int subStart = frameStart + (sf * frameStep) / SubFrameCount;
                int subEnd = frameStart + ((sf + 1) * frameStep) / SubFrameCount;
                double t = (sf + 0.5) / SubFrameCount;

                for (int i = 0; i < order; i++)
                    interpLars[i] = prevLars[i] + (cur.Lars[i] - prevLars[i]) * t;

                LarsToLpcCoefficients(interpLars, a);

                // First reflection coefficient k1 controls G.729 spectral tilt compensation
                double e0 = Math.Exp(interpLars[0]);
                double k1 = Math.Clamp((e0 - 1.0) / (e0 + 1.0), -0.95, 0.95);
                double tiltMu = Math.Clamp(0.38 * k1, -0.35, 0.35);

                // Compute perceptual post-filter coefficients: A(z/GammaNum) / A(z/GammaDen)
                double gN = GammaNum, gD = GammaDen;
                aPostNum[0] = 1.0;
                aPostDen[0] = 1.0;
                for (int i = 1; i <= order; i++)
                {
                    aPostNum[i] = a[i] * gN;
                    aPostDen[i] = a[i] * gD;
                    gN *= GammaNum;
                    gD *= GammaDen;
                }

                double gain = prevGain + (cur.Gain - prevGain) * t;
                double voicing = prevVoicing + (curVoicing - prevVoicing) * t;
                double pitchHz = (cur.VoicingLevel > 0 && prevPitch > 0)
                    ? prevPitch + (cur.PitchHz - prevPitch) * t
                    : cur.PitchHz;

                // Subtle micro-jitter (0.35%) breaks up mechanical periodicity without affecting pitch
                double jitter = 1.0 + (rng.NextDouble() * 2.0 - 1.0) * 0.0035;
                double periodSamples = (TargetSampleRate / Math.Clamp(pitchHz, MinPitchHz, MaxPitchHz)) * jitter;
                double dPhase = 2.0 * Math.PI / periodSamples;

                // Multi-Band Excitation (MBE) harmonic count up to 3,600 Hz with Schroeder phase dispersion
                // (eliminates metallic robot buzz AND keeps exact RMS = 1.0 across all pitches!)
                int maxHarmonic = Math.Clamp((int)(3600.0 / Math.Clamp(pitchHz, MinPitchHz, MaxPitchHz)), 4, 28);
                double harmNorm = Math.Sqrt(2.0 / maxHarmonic);

                for (int n = subStart; n < subEnd && n < totalSamples8k; n++)
                {
                    pitchPhase += dPhase;
                    if (pitchPhase >= 2.0 * Math.PI)
                        pitchPhase -= 2.0 * Math.PI;

                    // 1) RMS-normalized Schroeder-phase multi-harmonic excitation (crystal clear, non-robotic)
                    double voicedExc = 0.0;
                    if (voicing > 0.01)
                    {
                        double sumH = 0.0;
                        for (int h = 1; h <= maxHarmonic; h++)
                        {
                            // Schroeder quadratic phase disperses peak energy smoothly across the period
                            double schroederPhase = Math.PI * h * h / maxHarmonic;
                            sumH += Math.Cos(h * pitchPhase + schroederPhase);
                        }
                        voicedExc = sumH * harmNorm;
                    }

                    // 2) RMS-normalized unvoiced / consonant noise excitation (uniform[-1,1] has RMS = 1/sqrt(3))
                    double white = (rng.NextDouble() * 2.0 - 1.0) * 1.73205;
                    noiseLpState = 0.30 * white + 0.70 * noiseLpState;
                    double unvoicedExc = (white - 0.25 * noiseLpState);

                    // 3) Power-preserving mixed excitation (sqrt blending keeps constant energy!)
                    double vWeight = Math.Sqrt(voicing);
                    double uWeight = Math.Sqrt(Math.Max(0.0, 1.0 - voicing * 0.90));
                    double exc = voicedExc * vWeight + unvoicedExc * uWeight;

                    // 4) All-pole LPC synthesis filter
                    double y = exc * gain;
                    for (int i = 0; i < order; i++)
                        y -= a[i + 1] * lpcMem[i];

                    y = Math.Clamp(y, -8.0, 8.0);
                    for (int i = order - 1; i > 0; i--)
                        lpcMem[i] = lpcMem[i - 1];
                    lpcMem[0] = y;

                    // 5) G.729 perceptual formant post-filter + spectral tilt compensation (keeps voice bright & clear)
                    double postNum = y;
                    for (int i = 0; i < order; i++)
                        postNum += aPostNum[i + 1] * postNumMem[i];
                    for (int i = order - 1; i > 0; i--)
                        postNumMem[i] = postNumMem[i - 1];
                    postNumMem[0] = y;

                    double postOut = postNum;
                    for (int i = 0; i < order; i++)
                        postOut -= aPostDen[i + 1] * postDenMem[i];
                    postOut = Math.Clamp(postOut, -8.0, 8.0);
                    for (int i = order - 1; i > 0; i--)
                        postDenMem[i] = postDenMem[i - 1];
                    postDenMem[0] = postOut;

                    // Tilt compensation restores crisp highs attenuated by the formant post-filter
                    double tilted = postOut - tiltMu * tiltPrev;
                    tiltPrev = postOut;

                    // 6) De-emphasis filter
                    deEmphState = tilted + PreEmphasis * deEmphState;
                    synth8k[n] = deEmphState;
                }
            }

            Array.Copy(cur.Lars, prevLars, order);
            prevGain = cur.Gain;
            prevVoicing = curVoicing;
            if (cur.VoicingLevel > 0)
                prevPitch = cur.PitchHz;
        }

        // Upsample 2x (8 kHz -> 16 kHz) with cubic-like smooth interpolation + soft limiting
        var synth16k = new double[totalSamples8k * 2];
        double maxAbs = 0.0;
        for (int i = 0; i < totalSamples8k; i++)
        {
            double sPrev = i > 0 ? synth8k[i - 1] : synth8k[0];
            double s0 = synth8k[i];
            double s1 = i + 1 < totalSamples8k ? synth8k[i + 1] : s0;
            double s2 = i + 2 < totalSamples8k ? synth8k[i + 2] : s1;

            // Catmull-Rom midpoint for cleaner highs without aliasing
            double mid = 0.5625 * (s0 + s1) - 0.0625 * (sPrev + s2);
            synth16k[i * 2] = s0;
            synth16k[i * 2 + 1] = mid;
            double a0 = Math.Abs(s0);
            if (a0 > maxAbs) maxAbs = a0;
        }

        int fadeLen = Math.Min(synth16k.Length / 4, OutputWavSampleRate / 50);
        for (int i = 0; i < fadeLen; i++)
        {
            double env = (double)i / fadeLen;
            synth16k[i] *= env;
            synth16k[synth16k.Length - 1 - i] *= env;
        }

        double scale = maxAbs > 1e-6 ? 0.88 / maxAbs : 0.0;
        wavBytes = EncodeWavPcm16(synth16k, scale, OutputWavSampleRate);
        return true;
    }

    private static double VoicingRatio(int level) => level switch
    {
        0 => 0.0,
        1 => 0.35,
        2 => 0.72,
        _ => 1.0
    };

    private static double LevinsonDurbin(double[] r, int order, double[] reflectionK, out double[] a)
    {
        a = new double[order + 1];
        a[0] = 1.0;
        double err = r[0];
        var aPrev = new double[order + 1];

        for (int m = 1; m <= order; m++)
        {
            double acc = r[m];
            for (int j = 1; j < m; j++)
                acc += a[j] * r[m - j];

            double km = err > 1e-12 ? -acc / err : 0.0;
            km = Math.Clamp(km, -0.96, 0.96);
            reflectionK[m - 1] = km;

            Array.Copy(a, aPrev, m);
            a[m] = km;
            for (int j = 1; j < m; j++)
                a[j] = aPrev[j] + km * aPrev[m - j];

            err *= (1.0 - km * km);
            if (err < 1e-12) err = 1e-12;
        }

        return err;
    }

    private static void LarsToLpcCoefficients(double[] lars, double[] a)
    {
        int order = lars.Length;
        Array.Clear(a, 0, order + 1);
        a[0] = 1.0;
        var prev = new double[order + 1];

        for (int m = 1; m <= order; m++)
        {
            double e = Math.Exp(lars[m - 1]);
            double km = Math.Clamp((e - 1.0) / (e + 1.0), -0.96, 0.96);

            Array.Copy(a, prev, m);
            a[m] = km;
            for (int j = 1; j < m; j++)
                a[j] = prev[j] + km * prev[m - j];
        }
    }

    private static void DetectPitchAndVoicing(double[] frame, double energy, out int voicingLevel, out double pitchHz)
    {
        voicingLevel = 0;
        pitchHz = 160.0;

        if (energy < 1e-7)
            return;

        int minLag = (int)(TargetSampleRate / MaxPitchHz); // 16 samples (500 Hz)
        int maxLag = Math.Min(frame.Length - 20, (int)(TargetSampleRate / MinPitchHz)); // 106 samples (75 Hz)

        double bestCorr = 0.0;
        int bestLag = minLag;

        for (int lag = minLag; lag <= maxLag; lag++)
        {
            double num = 0.0, den1 = 0.0, den2 = 0.0;
            int len = frame.Length - lag;
            for (int i = 0; i < len; i++)
            {
                double x = frame[i];
                double y = frame[i + lag];
                num += x * y;
                den1 += x * x;
                den2 += y * y;
            }

            double corr = num / (Math.Sqrt(den1 * den2) + 1e-12);
            double weighted = corr * (1.0 - 0.06 * ((double)(lag - minLag) / Math.Max(1, maxLag - minLag)));
            if (weighted > bestCorr)
            {
                bestCorr = weighted;
                bestLag = lag;
            }
        }

        int zcr = 0;
        for (int i = 1; i < frame.Length; i++)
        {
            if ((frame[i] >= 0 && frame[i - 1] < 0) || (frame[i] < 0 && frame[i - 1] >= 0))
                zcr++;
        }
        double zcrRate = (double)zcr / frame.Length;

        pitchHz = (double)TargetSampleRate / bestLag;

        // Graduated 4-level voicing prevents abrupt robotic switching
        if (zcrRate > 0.38 || bestCorr < 0.28)
            voicingLevel = 0; // Unvoiced consonant / percussion
        else if (bestCorr < 0.44)
            voicingLevel = 1; // Soft mixed (breathy voice / textured music)
        else if (bestCorr < 0.62)
            voicingLevel = 2; // Strong mixed
        else
            voicingLevel = 3; // Clear voiced vowel / clean tone
    }

    private static void RemoveDcOffset(double[] samples)
    {
        double mean = 0.0;
        for (int i = 0; i < samples.Length; i++) mean += samples[i];
        mean /= Math.Max(1, samples.Length);
        for (int i = 0; i < samples.Length; i++) samples[i] -= mean;
    }

    private static void ApplyHighPass70Hz(double[] samples)
    {
        // 1st-order high-pass filter at ~70 Hz (alpha = 0.9465 at 8 kHz)
        const double alpha = 0.9465;
        double prevX = 0.0;
        double prevY = 0.0;
        for (int i = 0; i < samples.Length; i++)
        {
            double x = samples[i];
            double y = alpha * (prevY + x - prevX);
            prevX = x;
            prevY = y;
            samples[i] = y;
        }
    }

    private static double[] ResampleTo8kHz(float[] pcm, int sampleRate)
    {
        if (sampleRate == TargetSampleRate)
        {
            var direct = new double[pcm.Length];
            for (int i = 0; i < pcm.Length; i++) direct[i] = pcm[i];
            return direct;
        }

        double ratio = (double)sampleRate / TargetSampleRate;
        int outLen = Math.Max(1, (int)Math.Round(pcm.Length / ratio));
        var resampled = new double[outLen];

        int kernelRadius = Math.Max(0, (int)Math.Floor(ratio * 0.5));
        for (int i = 0; i < outLen; i++)
        {
            double srcPos = i * ratio;
            if (kernelRadius == 0)
            {
                int idx = Math.Clamp((int)srcPos, 0, pcm.Length - 1);
                int next = Math.Min(pcm.Length - 1, idx + 1);
                double frac = srcPos - idx;
                resampled[i] = pcm[idx] * (1.0 - frac) + pcm[next] * frac;
            }
            else
            {
                int c = (int)Math.Round(srcPos);
                int lo = Math.Max(0, c - kernelRadius);
                int hi = Math.Min(pcm.Length - 1, c + kernelRadius);
                double sum = 0.0;
                for (int j = lo; j <= hi; j++) sum += pcm[j];
                resampled[i] = sum / (hi - lo + 1);
            }
        }

        return resampled;
    }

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

    private static byte[] EncodeWavPcm16(double[] samples, double scale, int sampleRate)
    {
        int dataSize = samples.Length * 2;
        var wav = new byte[44 + dataSize];
        var span = wav.AsSpan();

        Encoding.ASCII.GetBytes("RIFF").CopyTo(span[..4]);
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(4, 4), 36 + dataSize);
        Encoding.ASCII.GetBytes("WAVE").CopyTo(span.Slice(8, 4));

        Encoding.ASCII.GetBytes("fmt ").CopyTo(span.Slice(12, 4));
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(16, 4), 16);
        BinaryPrimitives.WriteInt16LittleEndian(span.Slice(20, 2), 1);
        BinaryPrimitives.WriteInt16LittleEndian(span.Slice(22, 2), 1);
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(24, 4), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(28, 4), sampleRate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(span.Slice(32, 2), 2);
        BinaryPrimitives.WriteInt16LittleEndian(span.Slice(34, 2), 16);

        Encoding.ASCII.GetBytes("data").CopyTo(span.Slice(36, 4));
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(40, 4), dataSize);

        int offset = 44;
        for (int i = 0; i < samples.Length; i++)
        {
            double v = Math.Clamp(samples[i] * scale, -1.0, 1.0);
            short pcm = (short)Math.Round(v * short.MaxValue);
            BinaryPrimitives.WriteInt16LittleEndian(span.Slice(offset, 2), pcm);
            offset += 2;
        }

        return wav;
    }

    private readonly record struct LpcFrame(int VoicingLevel, double PitchHz, double Gain, double[] Lars);
}
