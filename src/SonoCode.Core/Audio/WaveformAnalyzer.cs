using SonoCode.Core.Models;

namespace SonoCode.Core.Audio;

public static class WaveformAnalyzer
{
    private const int FftSize = 1024;
    private static readonly double[] BandCentersHz = BuildBandCenters();

    public static double GetBandCenterFrequency(int bandIndex) =>
        BandCentersHz[Math.Clamp(bandIndex, 0, SonoCodeConstants.SpectralBands - 1)];

    public static SpectralData Analyze(float[] pcmSamplesMono, int sampleRate, int durationMs)
    {
        ArgumentNullException.ThrowIfNull(pcmSamplesMono);
        if (pcmSamplesMono.Length == 0)
            throw new ArgumentException("Las muestras PCM no pueden estar vacías.", nameof(pcmSamplesMono));
        if (sampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(sampleRate));
        if (durationMs <= 0 || durationMs > SonoCodeConstants.MaxDurationMs)
            throw new ArgumentOutOfRangeException(
                nameof(durationMs),
                $"La duración debe estar entre 1 ms y {SonoCodeConstants.MaxDurationMs} ms.");

        var waveformBars = ComputeWaveformBars(pcmSamplesMono, SonoCodeConstants.WaveformBars);
        var spectralGrid = ComputeSpectralGrid(pcmSamplesMono, sampleRate);

        return new SpectralData(durationMs, waveformBars, spectralGrid);
    }

    private static float[] ComputeWaveformBars(float[] samples, int barCount)
    {
        var bars = new float[barCount];
        float maxRms = 0f;
        double step = (double)samples.Length / barCount;

        for (int i = 0; i < barCount; i++)
        {
            int start = (int)(i * step);
            int end = Math.Min(samples.Length, Math.Max(start + 1, (int)((i + 1) * step)));
            double sumSq = 0;
            for (int j = start; j < end; j++)
            {
                double s = samples[j];
                sumSq += s * s;
            }

            float rms = (float)Math.Sqrt(sumSq / (end - start));
            bars[i] = rms;
            if (rms > maxRms) maxRms = rms;
        }

        if (maxRms > 1e-6f)
        {
            for (int i = 0; i < barCount; i++)
            {
                // Mild power curve so quieter sections remain visible
                bars[i] = MathF.Pow(Math.Clamp(bars[i] / maxRms, 0f, 1f), 0.75f);
            }
        }

        return bars;
    }

    private static byte[,] ComputeSpectralGrid(float[] samples, int sampleRate)
    {
        int cols = SonoCodeConstants.SpectralColumns;
        int bands = SonoCodeConstants.SpectralBands;
        var rawEnergy = new double[cols, bands];
        double globalMax = 0.0;

        var real = new double[FftSize];
        var imag = new double[FftSize];
        double colStep = (double)samples.Length / cols;
        double binWidth = (double)sampleRate / FftSize;
        double halfStepFactor = Math.Pow(2.0, 5.0 / (2.0 * (bands - 1)));

        for (int c = 0; c < cols; c++)
        {
            int center = (int)((c + 0.5) * colStep);
            int start = Math.Max(0, center - FftSize / 2);

            Array.Clear(real, 0, FftSize);
            Array.Clear(imag, 0, FftSize);

            int copyLen = Math.Min(FftSize, samples.Length - start);
            for (int i = 0; i < copyLen; i++)
            {
                // Hann window
                double w = 0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / (FftSize - 1)));
                real[i] = samples[start + i] * w;
            }

            FftInPlace(real, imag);

            for (int b = 0; b < bands; b++)
            {
                double fLow = BandCentersHz[b] / halfStepFactor;
                double fHigh = BandCentersHz[b] * halfStepFactor;

                int binLow = Math.Max(1, (int)Math.Floor(fLow / binWidth));
                int binHigh = Math.Min(FftSize / 2 - 1, (int)Math.Ceiling(fHigh / binWidth));

                double bandMax = 0.0;
                for (int k = binLow; k <= binHigh; k++)
                {
                    double mag = Math.Sqrt(real[k] * real[k] + imag[k] * imag[k]);
                    if (mag > bandMax) bandMax = mag;
                }

                rawEnergy[c, b] = bandMax;
                if (bandMax > globalMax) globalMax = bandMax;
            }
        }

        var grid = new byte[cols, bands];
        if (globalMax <= 1e-9)
            return grid;

        for (int c = 0; c < cols; c++)
        {
            for (int b = 0; b < bands; b++)
            {
                double norm = rawEnergy[c, b] / globalMax;
                double compressed = Math.Log(1.0 + 12.0 * norm) / Math.Log(13.0);

                byte level = compressed switch
                {
                    < 0.14 => 0,
                    < 0.40 => 1,
                    < 0.70 => 2,
                    _ => 3
                };
                grid[c, b] = level;
            }
        }

        return grid;
    }

    private static double[] BuildBandCenters()
    {
        var centers = new double[SonoCodeConstants.SpectralBands];
        double octaves = Math.Log2(SonoCodeConstants.MaxFrequencyHz / SonoCodeConstants.MinFrequencyHz);
        for (int b = 0; b < centers.Length; b++)
        {
            centers[b] = SonoCodeConstants.MinFrequencyHz * Math.Pow(2.0, octaves * b / (centers.Length - 1));
        }
        return centers;
    }

    private static void FftInPlace(double[] real, double[] imag)
    {
        int n = real.Length;
        int bits = (int)Math.Log2(n);

        for (int i = 0; i < n; i++)
        {
            int j = ReverseBits(i, bits);
            if (j > i)
            {
                (real[i], real[j]) = (real[j], real[i]);
                (imag[i], imag[j]) = (imag[j], imag[i]);
            }
        }

        for (int len = 2; len <= n; len <<= 1)
        {
            double angle = -2.0 * Math.PI / len;
            double wLenReal = Math.Cos(angle);
            double wLenImag = Math.Sin(angle);

            for (int i = 0; i < n; i += len)
            {
                double wReal = 1.0;
                double wImag = 0.0;
                int half = len >> 1;

                for (int j = 0; j < half; j++)
                {
                    int u = i + j;
                    int v = u + half;

                    double tReal = real[v] * wReal - imag[v] * wImag;
                    double tImag = real[v] * wImag + imag[v] * wReal;

                    real[v] = real[u] - tReal;
                    imag[v] = imag[u] - tImag;
                    real[u] += tReal;
                    imag[u] += tImag;

                    double nextWReal = wReal * wLenReal - wImag * wLenImag;
                    wImag = wReal * wLenImag + wImag * wLenReal;
                    wReal = nextWReal;
                }
            }
        }
    }

    private static int ReverseBits(int value, int bits)
    {
        int result = 0;
        for (int i = 0; i < bits; i++)
        {
            result = (result << 1) | (value & 1);
            value >>= 1;
        }
        return result;
    }
}
