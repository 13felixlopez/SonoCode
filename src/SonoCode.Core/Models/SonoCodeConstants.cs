namespace SonoCode.Core.Models;

public static class SonoCodeConstants
{
    public const int MaxDurationMs = 90_000;
    public const int MaxDurationSeconds = 90;

    public const string PngChunkType = "sNDa";
    public static readonly byte[] MagicBytes = [(byte)'S', (byte)'C', (byte)'O', (byte)'D'];
    public const byte PayloadVersion = 1;

    public const int CardWidth = 1080;
    public const int CardHeight = 1500;

    public const int WaveformBars = 96;
    public const int SpectralColumns = 64;
    public const int SpectralBands = 16;
    public const int SpectralLevels = 4; // 0..3

    public const double MinFrequencyHz = 110.0;   // A2
    public const double MaxFrequencyHz = 3520.0;  // A7
    public const int SynthSampleRate = 22050;

    public const int MaxDirectEmbedBytes = 600 * 1024; // 600 KB threshold for AAC compression
}
