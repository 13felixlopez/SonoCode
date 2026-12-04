using System.Buffers.Binary;
using System.Text;
using SonoCode.Core.Models;

namespace SonoCode.Core.Audio;

public static class SoundSynthesizer
{
    private static readonly double[] LevelGains = [0.0, 0.22, 0.55, 1.0];

    public static byte[] SynthesizeWav(SpectralData spectralData)
    {
        ArgumentNullException.ThrowIfNull(spectralData);

        int sampleRate = SonoCodeConstants.SynthSampleRate;
        int durationMs = Math.Clamp(spectralData.DurationMs, 500, SonoCodeConstants.MaxDurationMs);
        int totalSamples = (int)((long)sampleRate * durationMs / 1000L);
        int cols = SonoCodeConstants.SpectralColumns;
        int bands = SonoCodeConstants.SpectralBands;

        var buffer = new double[totalSamples];
        var phases = new double[bands];
        var phaseIncrements = new double[bands];
        var prevGains = new double[bands];

        for (int b = 0; b < bands; b++)
        {
            double freq = WaveformAnalyzer.GetBandCenterFrequency(b);
            phaseIncrements[b] = 2.0 * Math.PI * freq / sampleRate;
        }

        double samplesPerCol = (double)totalSamples / cols;
        int fadeSamples = Math.Max(1, (int)(samplesPerCol * 0.18));
        double maxAbs = 0.0;

        for (int c = 0; c < cols; c++)
        {
            int start = (int)(c * samplesPerCol);
            int end = c == cols - 1 ? totalSamples : (int)((c + 1) * samplesPerCol);

            var targetGains = new double[bands];
            for (int b = 0; b < bands; b++)
            {
                byte lvl = (byte)Math.Clamp(spectralData.SpectralGrid[c, b], (byte)0, (byte)3);
                // Slightly attenuate upper frequencies for a warmer sound
                double tilt = 1.0 - 0.35 * ((double)b / (bands - 1));
                targetGains[b] = LevelGains[lvl] * tilt;
            }

            for (int i = start; i < end; i++)
            {
                int local = i - start;
                double t = local < fadeSamples ? (double)local / fadeSamples : 1.0;

                double sample = 0.0;
                for (int b = 0; b < bands; b++)
                {
                    double gain = prevGains[b] + (targetGains[b] - prevGains[b]) * t;
                    if (gain > 1e-4)
                    {
                        sample += Math.Sin(phases[b]) * gain;
                    }

                    phases[b] += phaseIncrements[b];
                    if (phases[b] >= 2.0 * Math.PI)
                        phases[b] -= 2.0 * Math.PI;
                }

                buffer[i] = sample;
                double abs = Math.Abs(sample);
                if (abs > maxAbs) maxAbs = abs;
            }

            Array.Copy(targetGains, prevGains, bands);
        }

        // Apply gentle global fade-in and fade-out (25 ms)
        int edgeFade = Math.Min(totalSamples / 4, sampleRate / 40);
        for (int i = 0; i < edgeFade; i++)
        {
            double env = (double)i / edgeFade;
            buffer[i] *= env;
            buffer[totalSamples - 1 - i] *= env;
        }

        double scale = maxAbs > 1e-6 ? 0.85 / maxAbs : 0.0;
        return EncodeWavPcm16(buffer, scale, sampleRate);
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
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(16, 4), 16); // PCM chunk size
        BinaryPrimitives.WriteInt16LittleEndian(span.Slice(20, 2), 1);  // PCM format
        BinaryPrimitives.WriteInt16LittleEndian(span.Slice(22, 2), 1);  // Mono
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(24, 4), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(28, 4), sampleRate * 2); // Byte rate
        BinaryPrimitives.WriteInt16LittleEndian(span.Slice(32, 2), 2);  // Block align
        BinaryPrimitives.WriteInt16LittleEndian(span.Slice(34, 2), 16); // Bits per sample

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
}
