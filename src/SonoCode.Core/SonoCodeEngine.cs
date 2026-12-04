using SkiaSharp;
using SonoCode.Core.Audio;
using SonoCode.Core.Imaging;
using SonoCode.Core.Models;

namespace SonoCode.Core;

public sealed class SonoCodeEngine
{
    public byte[] EncodeCard(
        ProcessedAudio audio,
        string title,
        CardTheme theme = CardTheme.Midnight,
        byte[]? logoPngBytes = null)
    {
        ArgumentNullException.ThrowIfNull(audio);

        if (audio.DurationMs <= 0 || audio.DurationMs > SonoCodeConstants.MaxDurationMs)
        {
            throw new ArgumentOutOfRangeException(
                nameof(audio),
                $"El audio dura {audio.DurationMs / 1000.0:0.0} segundos. El máximo permitido es 90 segundos.");
        }

        var spectralData = WaveformAnalyzer.Analyze(audio.PcmSamplesMono, audio.PcmSampleRate, audio.DurationMs);
        var cardPng = CardRenderer.RenderCardPng(spectralData, title, theme, logoPngBytes);
        var payload = new AudioPayload(audio.Format, audio.DurationMs, audio.CompressedAudioBytes);

        return PngAudioCodec.Embed(cardPng, payload);
    }

    public DecodeResult DecodeImage(byte[] imageBytes)
    {
        if (imageBytes is null || imageBytes.Length == 0)
            return new DecodeResult(false, DecodeMode.None, AudioFormat.Unknown, 0, null, "La imagen está vacía.");

        // 1) Try HD original audio chunk (sNDa)
        var embedded = PngAudioCodec.Extract(imageBytes, out _);
        if (embedded is not null)
        {
            return new DecodeResult(
                Success: true,
                Mode: DecodeMode.OriginalAudioHd,
                AudioFormat: embedded.Format,
                DurationMs: embedded.DurationMs,
                AudioBytes: embedded.AudioBytes);
        }

        // 2) Fallback: Decode visual spectral band (screenshot / camera photo)
        using var bitmap = SKBitmap.Decode(imageBytes);
        if (bitmap is null)
        {
            return new DecodeResult(false, DecodeMode.None, AudioFormat.Unknown, 0, null, "No se pudo leer el archivo de imagen.");
        }

        if (!SpectralBandCodec.TryDecode(bitmap, out var spectralData, out var error) || spectralData is null)
        {
            return new DecodeResult(
                false,
                DecodeMode.None,
                AudioFormat.Unknown,
                0,
                null,
                error ?? "No se detectó una tarjeta SonoCode reconocible.");
        }

        var wavBytes = SoundSynthesizer.SynthesizeWav(spectralData);
        return new DecodeResult(
            Success: true,
            Mode: DecodeMode.VisualSpectralSynthesis,
            AudioFormat: AudioFormat.Wav,
            DurationMs: spectralData.DurationMs,
            AudioBytes: wavBytes);
    }
}
