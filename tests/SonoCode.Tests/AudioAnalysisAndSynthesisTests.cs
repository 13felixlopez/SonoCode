using System.Text;
using SonoCode.Core.Audio;
using SonoCode.Core.Models;
using Xunit;

namespace SonoCode.Tests;

public class AudioAnalysisAndSynthesisTests
{
    [Fact]
    public void Analyze_440HzSineWave_DetectsPeakIn440HzBand()
    {
        int sampleRate = 16000;
        int durationMs = 3000;
        var samples = new float[sampleRate * 3];
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = MathF.Sin(2f * MathF.PI * 440f * i / sampleRate);
        }

        var spectral = WaveformAnalyzer.Analyze(samples, sampleRate, durationMs);

        Assert.Equal(SonoCodeConstants.WaveformBars, spectral.WaveformBars.Length);
        Assert.Equal(SonoCodeConstants.SpectralColumns, spectral.SpectralGrid.GetLength(0));
        Assert.Equal(SonoCodeConstants.SpectralBands, spectral.SpectralGrid.GetLength(1));

        // Band 6 corresponds exactly to 440 Hz (110 * 2^(5 * 6 / 15) = 440 Hz)
        Assert.InRange(WaveformAnalyzer.GetBandCenterFrequency(6), 439.0, 441.0);

        int strongHits = 0;
        for (int c = 4; c < SonoCodeConstants.SpectralColumns - 4; c++)
        {
            if (spectral.SpectralGrid[c, 6] == 3)
                strongHits++;
        }

        Assert.True(strongHits > 40, $"Expected band 6 (440Hz) to dominate, got {strongHits} strong columns.");
    }

    [Fact]
    public void SynthesizeWav_ProducesValidRiffWaveWithExpectedDuration()
    {
        var grid = new byte[SonoCodeConstants.SpectralColumns, SonoCodeConstants.SpectralBands];
        for (int c = 0; c < SonoCodeConstants.SpectralColumns; c++)
        {
            grid[c, 6] = 3; // 440 Hz
        }

        var spectral = new SpectralData(2000, new float[SonoCodeConstants.WaveformBars], grid);
        var wav = SoundSynthesizer.SynthesizeWav(spectral);

        Assert.True(wav.Length > 44);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(wav, 8, 4));

        int expectedDataBytes = SonoCodeConstants.SynthSampleRate * 2 * 2; // 2s * 2 bytes/sample
        Assert.Equal(44 + expectedDataBytes, wav.Length);
    }
}
