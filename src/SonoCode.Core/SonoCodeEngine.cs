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
        byte[]? logoPngBytes = null,
        byte[]? snacNeuralPayload = null)
    {
        ArgumentNullException.ThrowIfNull(audio);

        if (audio.DurationMs <= 0 || audio.DurationMs > SonoCodeConstants.MaxDurationMs)
        {
            throw new ArgumentOutOfRangeException(
                nameof(audio),
                $"El audio dura {audio.DurationMs / 1000.0:0.0} segundos. El máximo permitido es {SonoCodeConstants.MaxDurationSeconds} segundos.");
        }

        var spectralData = WaveformAnalyzer.Analyze(audio.PcmSamplesMono, audio.PcmSampleRate, audio.DurationMs);
        byte[]? opusPayload = snacNeuralPayload is { Length: > 0 }
            ? null
            : OpusAudioCodec.Encode(
                audio.PcmSamplesMono,
                audio.PcmSampleRate,
                audio.DurationMs,
                OpusAudioCodec.MaxQrBinaryBytes);
        var cardPng = CardRenderer.RenderCardPng(
            spectralData,
            title,
            theme,
            logoPngBytes,
            lpcPayload: null,
            opusPayload: opusPayload,
            snacNeuralPayload: snacNeuralPayload);
        var payload = new AudioPayload(audio.Format, audio.DurationMs, audio.CompressedAudioBytes);

        return PngAudioCodec.Embed(cardPng, payload);
    }

    /// <summary>
    /// Fast-path decoder for live camera QR scanning (Google ML Kit): decodes "SC1:..." Opus Base45 QR text in ~5 ms.
    /// </summary>
    public DecodeResult DecodeQrText(string qrText)
    {
        if (QrOpusCodec.TryDecodeQrText(qrText, out var opusWav, out var opusDurationMs) && opusWav is not null)
        {
            return new DecodeResult(
                Success: true,
                Mode: DecodeMode.VisualSpectralSynthesis,
                AudioFormat: AudioFormat.Wav,
                DurationMs: opusDurationMs,
                AudioBytes: opusWav);
        }

        return new DecodeResult(
            false,
            DecodeMode.None,
            AudioFormat.Unknown,
            0,
            null,
            "Este código QR no contiene un audio SonoCode válido.");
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

        // 2) Fallback: Decode visual code (camera photo of tattoo/screen/paper or screenshot)
        // Apply EXIF orientation + anti-moiré downscaling first
        using var bitmap = ImagePreprocessor.DecodeOrientedAndScaled(imageBytes);
        if (bitmap is null)
        {
            return new DecodeResult(false, DecodeMode.None, AudioFormat.Unknown, 0, null, "No se pudo leer el archivo de imagen.");
        }

        // 2a) Primary: Standard ISO QR carrying high-clarity Opus audio (Base45)
        if (QrOpusCodec.TryDecodeBitmap(bitmap, out var opusWav, out var opusDurationMs) && opusWav is not null)
        {
            return new DecodeResult(
                Success: true,
                Mode: DecodeMode.VisualSpectralSynthesis,
                AudioFormat: AudioFormat.Wav,
                DurationMs: opusDurationMs,
                AudioBytes: opusWav);
        }

        // 2b) Backward compatibility: SonoMatrix 2D optical code with embedded LPC voice/audio + Reed-Solomon
        if (SonoMatrixCodec.TryDecode(bitmap, out var lpcBytes, out var matrixError) && lpcBytes is not null)
        {
            if (LpcAudioCodec.TryDecodeToWav(lpcBytes, out var lpcWav, out var lpcDurationMs) && lpcWav is not null)
            {
                return new DecodeResult(
                    Success: true,
                    Mode: DecodeMode.VisualSpectralSynthesis,
                    AudioFormat: AudioFormat.Wav,
                    DurationMs: lpcDurationMs,
                    AudioBytes: lpcWav);
            }
        }

        // 2b) Backward compatibility: WaveCode V2 soundwave
        if (TattooWaveCodec.TryDecode(bitmap, out var waveData, out _) && waveData is not null)
        {
            var wavBytes = SoundSynthesizer.SynthesizeWaveCodeWav(waveData);
            return new DecodeResult(
                Success: true,
                Mode: DecodeMode.VisualSpectralSynthesis,
                AudioFormat: AudioFormat.Wav,
                DurationMs: waveData.DurationMs,
                AudioBytes: wavBytes);
        }

        // 2c) Backward compatibility: Legacy V1 spectral band grid
        if (SpectralBandCodec.TryDecode(bitmap, out var spectralData, out _) && spectralData is not null)
        {
            var wavBytes = SoundSynthesizer.SynthesizeWav(spectralData);
            return new DecodeResult(
                Success: true,
                Mode: DecodeMode.VisualSpectralSynthesis,
                AudioFormat: AudioFormat.Wav,
                DurationMs: spectralData.DurationMs,
                AudioBytes: wavBytes);
        }

        return new DecodeResult(
            false,
            DecodeMode.None,
            AudioFormat.Unknown,
            0,
            null,
            matrixError ?? "No se detectó un código SonoCode reconocible en esta imagen.");
    }
}
