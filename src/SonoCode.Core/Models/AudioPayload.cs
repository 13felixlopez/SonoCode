namespace SonoCode.Core.Models;

public sealed record AudioPayload(
    AudioFormat Format,
    int DurationMs,
    byte[] AudioBytes);

public enum CardTheme
{
    Midnight = 0,
    EditorialPaper = 1,
    NeonCyan = 2,
    TattooStencil = 3
}

public enum CodeVisualStyle
{
    CloudTattooQr = 0,   // Tiny 29x29 ECC-H (30%) tattooable QR + Firebase HD Audio + Offline Cache
    HighFidelityQr = 1,  // 100% Serverless QR with Opus / SNAC 24kHz AI
    TattooWave = 2       // Minimalist 3-line vertical bar wave (ZERO QR squares)
}

public sealed record SpectralData(
    int DurationMs,
    float[] WaveformBars,
    byte[,] SpectralGrid) // [SpectralColumns, SpectralBands], values 0..3
{
    public int DurationSeconds => Math.Clamp((int)Math.Round(DurationMs / 1000.0), 1, SonoCodeConstants.MaxDurationSeconds);
}

public sealed record WaveCodeData(
    int DurationMs,
    float[] PitchTrack,   // [WaveBarCount], 0..1 mapped logarithmically to 110..2200 Hz
    float[] EnergyTrack)  // [WaveBarCount], 0..1 loudness envelope
{
    public int DurationSeconds => Math.Clamp((int)Math.Round(DurationMs / 1000.0), 1, SonoCodeConstants.MaxDurationSeconds);
}

public enum DecodeMode
{
    None = 0,
    OriginalAudioHd = 1,
    VisualSpectralSynthesis = 2
}

public sealed record DecodeResult(
    bool Success,
    DecodeMode Mode,
    AudioFormat AudioFormat,
    int DurationMs,
    byte[]? AudioBytes,
    string? ErrorMessage = null);

public sealed record ProcessedAudio(
    string SuggestedTitle,
    AudioFormat Format,
    int DurationMs,
    byte[] CompressedAudioBytes,
    float[] PcmSamplesMono,
    int PcmSampleRate);
