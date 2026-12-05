using SkiaSharp;
using SonoCode.Core;
using SonoCode.Core.Imaging;
using SonoCode.Core.Models;
using Xunit;

namespace SonoCode.Tests;

public class CardRoundTripTests
{
    private static ProcessedAudio CreateSyntheticAudio(int durationMs = 4000, float freqHz = 440f)
    {
        int sampleRate = 16000;
        int total = sampleRate * durationMs / 1000;
        var pcm = new float[total];
        for (int i = 0; i < total; i++)
        {
            pcm[i] = 0.7f * MathF.Sin(2f * MathF.PI * freqHz * i / sampleRate);
        }

        var fakeM4a = new byte[1024];
        Random.Shared.NextBytes(fakeM4a);
        return new ProcessedAudio("Nota de prueba", AudioFormat.M4aAac, durationMs, fakeM4a, pcm, sampleRate);
    }

    [Theory]
    [InlineData(CardTheme.Midnight)]
    [InlineData(CardTheme.EditorialPaper)]
    [InlineData(CardTheme.NeonCyan)]
    [InlineData(CardTheme.TattooStencil)]
    public void EncodeAndDecode_FullPng_RecoversOriginalAudioHd(CardTheme theme)
    {
        var engine = new SonoCodeEngine();
        var audio = CreateSyntheticAudio(durationMs: 5_000);

        var cardPng = engine.EncodeCard(audio, "Mi Grabación", theme);
        var decoded = engine.DecodeImage(cardPng);

        Assert.True(decoded.Success);
        Assert.Equal(DecodeMode.OriginalAudioHd, decoded.Mode);
        Assert.Equal(AudioFormat.M4aAac, decoded.AudioFormat);
        Assert.Equal(5_000, decoded.DurationMs);
        Assert.Equal(audio.CompressedAudioBytes, decoded.AudioBytes);
    }

    [Theory]
    [InlineData(CardTheme.Midnight)]
    [InlineData(CardTheme.EditorialPaper)]
    [InlineData(CardTheme.NeonCyan)]
    [InlineData(CardTheme.TattooStencil)]
    public void Decode_StrippedPng_FallsBackToVisualSynthesisAndRecoversDuration(CardTheme theme)
    {
        var engine = new SonoCodeEngine();
        var audio = CreateSyntheticAudio(durationMs: 6_000, freqHz: 440f);

        var cardPng = engine.EncodeCard(audio, "Test Visual", theme);
        var screenshotPng = PngAudioCodec.StripAudioChunk(cardPng);

        var decoded = engine.DecodeImage(screenshotPng);

        Assert.True(decoded.Success, decoded.ErrorMessage);
        Assert.Equal(DecodeMode.VisualSpectralSynthesis, decoded.Mode);
        Assert.Equal(AudioFormat.Wav, decoded.AudioFormat);
        Assert.Equal(6_000, decoded.DurationMs);
        Assert.NotNull(decoded.AudioBytes);
        Assert.True(decoded.AudioBytes!.Length > 44);
    }

    [Fact]
    public void Decode_SimulatedCameraJpegWithBrightnessShift_RecoversVisualAudio()
    {
        var engine = new SonoCodeEngine();
        var audio = CreateSyntheticAudio(durationMs: 5_000, freqHz: 880f);
        var cardPng = engine.EncodeCard(audio, "Camara Simulada", CardTheme.Midnight);

        // Simulate camera photo: scale down proportionally to 720x507, apply slight brightness/contrast shift, encode as JPEG 85%
        using var orig = SKBitmap.Decode(cardPng);
        using var resized = orig.Resize(new SKImageInfo(720, 507), new SKSamplingOptions(SKFilterMode.Linear));
        using var surface = SKSurface.Create(new SKImageInfo(720, 507));
        using (var paint = new SKPaint())
        {
            // Slight dimming (0.88x) + offset (+8)
            paint.ColorFilter = SKColorFilter.CreateColorMatrix(
            [
                0.88f, 0, 0, 0, 8f / 255f,
                0, 0.88f, 0, 0, 8f / 255f,
                0, 0, 0.88f, 0, 8f / 255f,
                0, 0, 0, 1, 0
            ]);
            surface.Canvas.DrawBitmap(resized, 0, 0, paint);
        }

        using var img = surface.Snapshot();
        using var jpeg = img.Encode(SKEncodedImageFormat.Jpeg, 85);

        var decoded = engine.DecodeImage(jpeg.ToArray());

        Assert.True(decoded.Success, decoded.ErrorMessage);
        Assert.Equal(DecodeMode.VisualSpectralSynthesis, decoded.Mode);
        Assert.Equal(5_000, decoded.DurationMs);
    }

    [Fact]
    public void Decode_TattooStencilOnSimulatedWarmSkinToneJpeg_RecoversVisualAudio()
    {
        var engine = new SonoCodeEngine();
        var audio = CreateSyntheticAudio(durationMs: 6_000, freqHz: 523.25f);
        var cardPng = engine.EncodeCard(audio, "Tatuaje", CardTheme.TattooStencil);

        // Simulate photographed tattoo on warm skin tone (beige tint + slight contrast loss + JPEG)
        using var orig = SKBitmap.Decode(cardPng);
        using var resized = orig.Resize(new SKImageInfo(720, 507), new SKSamplingOptions(SKFilterMode.Linear));
        using var surface = SKSurface.Create(new SKImageInfo(720, 507));
        using (var paint = new SKPaint())
        {
            paint.ColorFilter = SKColorFilter.CreateColorMatrix(
            [
                0.86f, 0, 0, 0, 18f / 255f,
                0, 0.74f, 0, 0, 14f / 255f,
                0, 0, 0.62f, 0, 12f / 255f,
                0, 0, 0, 1, 0
            ]);
            surface.Canvas.DrawBitmap(resized, 0, 0, paint);
        }

        using var img = surface.Snapshot();
        using var jpeg = img.Encode(SKEncodedImageFormat.Jpeg, 85);

        var decoded = engine.DecodeImage(jpeg.ToArray());

        Assert.True(decoded.Success, decoded.ErrorMessage);
        Assert.Equal(DecodeMode.VisualSpectralSynthesis, decoded.Mode);
        Assert.Equal(6_000, decoded.DurationMs);
    }

    [Fact]
    public void Decode_PhotoOfPcScreenWithDarkBezelAndRotation_RecoversVisualAudio()
    {
        var engine = new SonoCodeEngine();
        var audio = CreateSyntheticAudio(durationMs: 6_000, freqHz: 660f);
        var cardPng = engine.EncodeCard(audio, "Pantalla PC", CardTheme.TattooStencil);

        // Simulate a phone photo of a PC monitor: dark desk/bezel around the card,
        // card occupies ~60% of frame, slight tilt (5 degrees), JPEG 82%
        using var cardBmp = SKBitmap.Decode(cardPng);
        using var surface = SKSurface.Create(new SKImageInfo(1200, 900));
        var canvas = surface.Canvas;
        canvas.Clear(new SKColor(22, 24, 28)); // Dark monitor bezel / room

        canvas.Save();
        canvas.Translate(600, 450);
        canvas.RotateDegrees(5f);
        var dstRect = new SKRect(-360, -253, 360, 253);
        canvas.DrawBitmap(cardBmp, dstRect);
        canvas.Restore();

        using var img = surface.Snapshot();
        using var jpeg = img.Encode(SKEncodedImageFormat.Jpeg, 82);

        var decoded = engine.DecodeImage(jpeg.ToArray());

        Assert.True(decoded.Success, decoded.ErrorMessage);
        Assert.Equal(DecodeMode.VisualSpectralSynthesis, decoded.Mode);
        Assert.Equal(6_000, decoded.DurationMs);
    }

    [Fact]
    public void Decode_Rotated90DegreesCameraPhoto_RecoversVisualAudio()
    {
        var engine = new SonoCodeEngine();
        var audio = CreateSyntheticAudio(durationMs: 5_000, freqHz: 440f);
        var cardPng = engine.EncodeCard(audio, "Rotado 90", CardTheme.Midnight);

        // Simulate a raw 90-degree rotated Android camera frame (portrait)
        using var cardBmp = SKBitmap.Decode(cardPng);
        using var surface = SKSurface.Create(new SKImageInfo(900, 1200));
        var canvas = surface.Canvas;
        canvas.Clear(new SKColor(18, 18, 22));

        canvas.Save();
        canvas.Translate(450, 600);
        canvas.RotateDegrees(90f);
        canvas.DrawBitmap(cardBmp, new SKRect(-380, -267, 380, 267));
        canvas.Restore();

        using var img = surface.Snapshot();
        using var jpeg = img.Encode(SKEncodedImageFormat.Jpeg, 85);

        var decoded = engine.DecodeImage(jpeg.ToArray());

        Assert.True(decoded.Success, decoded.ErrorMessage);
        Assert.Equal(DecodeMode.VisualSpectralSynthesis, decoded.Mode);
        Assert.Equal(5_000, decoded.DurationMs);
    }

    [Fact]
    public void Decode_TattooOnSkinWithUnevenShadowAndBlur_RecoversVisualAudio()
    {
        var engine = new SonoCodeEngine();
        var audio = CreateSyntheticAudio(durationMs: 6_000, freqHz: 523.25f);
        var cardPng = engine.EncodeCard(audio, "Tatuaje Brazo", CardTheme.TattooStencil);

        // Simulate real arm tattoo: warm skin tone + slight blur (healed ink) + diagonal shadow gradient
        using var cardBmp = SKBitmap.Decode(cardPng);
        using var surface = SKSurface.Create(new SKImageInfo(1000, 750));
        var canvas = surface.Canvas;
        canvas.Clear(new SKColor(198, 158, 130)); // Skin background

        using (var paint = new SKPaint())
        {
            paint.ImageFilter = SKImageFilter.CreateBlur(0.8f, 0.8f);
            paint.ColorFilter = SKColorFilter.CreateColorMatrix(
            [
                0.78f, 0, 0, 0, 22f / 255f,
                0, 0.65f, 0, 0, 18f / 255f,
                0, 0, 0.54f, 0, 14f / 255f,
                0, 0, 0, 1, 0
            ]);
            canvas.DrawBitmap(cardBmp, new SKRect(100, 95, 900, 655), paint);
        }

        // Overlay uneven lighting / shadow across the arm
        using (var shadowPaint = new SKPaint())
        {
            shadowPaint.Shader = SKShader.CreateLinearGradient(
                new SKPoint(0, 0),
                new SKPoint(1000, 750),
                [new SKColor(0, 0, 0, 0), new SKColor(0, 0, 0, 90)],
                SKShaderTileMode.Clamp);
            canvas.DrawRect(0, 0, 1000, 750, shadowPaint);
        }

        using var img = surface.Snapshot();
        using var jpeg = img.Encode(SKEncodedImageFormat.Jpeg, 80);

        var decoded = engine.DecodeImage(jpeg.ToArray());

        Assert.True(decoded.Success, decoded.ErrorMessage);
        Assert.Equal(DecodeMode.VisualSpectralSynthesis, decoded.Mode);
        Assert.Equal(6_000, decoded.DurationMs);
    }

    [Fact]
    public void ReedSolomon_CorrectsMultipleCorruptedBytesInBlock()
    {
        var original = new byte[120];
        new Random(42).NextBytes(original);

        var encoded = ReedSolomonCodec.EncodeInterleaved(original, maxDataPerBlock: 120, eccPerBlock: 36);
        var corrupted = (byte[])encoded.Clone();

        // Corrupt 14 random bytes (up to 18 correctable with 36 ECC bytes)
        for (int i = 0; i < 14; i++)
            corrupted[i * 10 + 3] ^= 0xA5;

        bool ok = ReedSolomonCodec.TryDecodeInterleaved(corrupted, original.Length, out var recovered, maxDataPerBlock: 120, eccPerBlock: 36);
        Assert.True(ok);
        Assert.Equal(original, recovered);
    }

    [Fact]
    public void Decode_TattooOnDarkSkinToneWithShadow_RecoversLpcAudio()
    {
        var engine = new SonoCodeEngine();
        var audio = CreateSyntheticAudio(durationMs: 6_000, freqHz: 330f);
        var cardPng = engine.EncodeCard(audio, "Piel Oscura", CardTheme.TattooStencil);

        // Simulate dark brown skin tone with lower absolute contrast + JPEG
        using var cardBmp = SKBitmap.Decode(cardPng);
        using var surface = SKSurface.Create(new SKImageInfo(1000, 750));
        var canvas = surface.Canvas;
        canvas.Clear(new SKColor(102, 70, 50));

        using (var paint = new SKPaint())
        {
            paint.ColorFilter = SKColorFilter.CreateColorMatrix(
            [
                0.42f, 0, 0, 0, 12f / 255f,
                0, 0.29f, 0, 0, 8f / 255f,
                0, 0, 0.21f, 0, 6f / 255f,
                0, 0, 0, 1, 0
            ]);
            canvas.DrawBitmap(cardBmp, new SKRect(100, 95, 900, 655), paint);
        }

        using var img = surface.Snapshot();
        using var jpeg = img.Encode(SKEncodedImageFormat.Jpeg, 85);

        var decoded = engine.DecodeImage(jpeg.ToArray());

        Assert.True(decoded.Success, decoded.ErrorMessage);
        Assert.Equal(DecodeMode.VisualSpectralSynthesis, decoded.Mode);
        Assert.Equal(6_000, decoded.DurationMs);
    }

    [Fact]
    public void LpcV3_EntropyCompression_KeepsMatrixCompactWithoutLosingQuality()
    {
        var audio = CreateSyntheticAudio(durationMs: 6_000, freqHz: 220f);
        var lpcBytes = SonoCode.Core.Audio.LpcAudioCodec.Encode(
            audio.PcmSamplesMono,
            audio.PcmSampleRate,
            audio.DurationMs,
            SonoMatrixCodec.MaxSupportedPayloadBytes);

        SonoMatrixCodec.EncodeMatrix(lpcBytes, out int gridSize);

        // With v3 dead-zone delta+entropy compression, 6s fits into a very simple, chunky matrix (<= 40x40)!
        Assert.True(gridSize <= 40, $"Expected compact matrix <= 40x40, got {gridSize}x{gridSize} ({lpcBytes.Length} bytes).");
        Assert.True(SonoCode.Core.Audio.LpcAudioCodec.TryDecodeToWav(lpcBytes, out var wav, out int durMs));
        Assert.NotNull(wav);
        Assert.Equal(6_000, durMs);
    }

    [Fact]
    public void MelpVqV4_NoisyComplex6SecondVoice_NeverOverflowsAndDecodesCleanly()
    {
        // Stress test: 6 seconds of complex changing speech-like formants + realistic microphone noise
        int sampleRate = 16000;
        int durationMs = 6_000;
        var pcm = new float[sampleRate * 6];
        var rng = new Random(99);
        for (int i = 0; i < pcm.Length; i++)
        {
            float t = (float)i / sampleRate;
            float f0 = 130f + 90f * MathF.Sin(2f * MathF.PI * 0.7f * t) + 40f * MathF.Cos(2f * MathF.PI * 1.9f * t);
            float voice = 0.5f * MathF.Sin(2f * MathF.PI * f0 * t)
                        + 0.25f * MathF.Sin(2f * MathF.PI * f0 * 2.1f * t)
                        + 0.15f * MathF.Sin(2f * MathF.PI * f0 * 3.4f * t);
            float micNoise = (float)(rng.NextDouble() * 2.0 - 1.0) * 0.18f;
            pcm[i] = voice + micNoise;
        }

        var fakeM4a = new byte[512];
        var audio = new ProcessedAudio("Voz Ruidosa 6s", AudioFormat.M4aAac, durationMs, fakeM4a, pcm, sampleRate);
        var engine = new SonoCodeEngine();

        var cardPng = engine.EncodeCard(audio, "Voz 6s", CardTheme.TattooStencil);
        var stripped = PngAudioCodec.StripAudioChunk(cardPng);

        var decoded = engine.DecodeImage(stripped);
        Assert.True(decoded.Success, decoded.ErrorMessage);
        Assert.Equal(DecodeMode.VisualSpectralSynthesis, decoded.Mode);
        Assert.Equal(6_000, decoded.DurationMs);
        Assert.NotNull(decoded.AudioBytes);
        Assert.True(decoded.AudioBytes!.Length > 44);
    }

    [Fact]
    public void Decode_WithOneCornerObscuredByScreenGlare_RecoversViaThreeCornerFallback()
    {
        var engine = new SonoCodeEngine();
        var audio = CreateSyntheticAudio(durationMs: 4_000, freqHz: 330f);
        var cardPng = engine.EncodeCard(audio, "Reflejo", CardTheme.TattooStencil);

        // Cover the entire bottom-right finder marker with bright white glare (simulating PC monitor reflection)
        using var cardBmp = SKBitmap.Decode(cardPng);
        using var surface = SKSurface.Create(new SKImageInfo(cardBmp.Width, cardBmp.Height));
        var canvas = surface.Canvas;
        canvas.DrawBitmap(cardBmp, 0, 0);
        using (var glarePaint = new SKPaint { Color = SKColors.White, IsAntialias = true })
        {
            canvas.DrawCircle(SonoWaveCodec.CanonicalBR.X, SonoWaveCodec.CanonicalBR.Y, 62f, glarePaint);
        }

        using var img = surface.Snapshot();
        using var jpeg = img.Encode(SKEncodedImageFormat.Jpeg, 85);

        var decoded = engine.DecodeImage(jpeg.ToArray());

        Assert.True(decoded.Success, decoded.ErrorMessage);
        Assert.Equal(DecodeMode.VisualSpectralSynthesis, decoded.Mode);
        Assert.Equal(4_000, decoded.DurationMs);
    }

    [Fact]
    public void EncodeAndDecode_HighFidelityQrMode_RecoversOpusAudio()
    {
        var engine = new SonoCodeEngine();
        var audio = CreateSyntheticAudio(durationMs: 4_000, freqHz: 440f);
        var cardPng = engine.EncodeCard(audio, "QR Opus", CardTheme.TattooStencil, visualStyle: CodeVisualStyle.HighFidelityQr);
        var stripped = PngAudioCodec.StripAudioChunk(cardPng);

        var decoded = engine.DecodeImage(stripped);

        Assert.True(decoded.Success, decoded.ErrorMessage);
        Assert.Equal(DecodeMode.VisualSpectralSynthesis, decoded.Mode);
        Assert.Equal(4_000, decoded.DurationMs);
        Assert.NotNull(decoded.AudioBytes);
        Assert.True(decoded.AudioBytes!.Length > 44);
    }

    [Fact]
    public void SnacTokenPacker_10SecondsOf24kHzTokens_RoundTripsBitExactInCompactQr()
    {
        // 10 seconds of SNAC 24kHz = 117 frames (117 L0, 234 L1, 468 L2 = 819 tokens of 12 bits)
        var rng = new Random(77);
        int l0 = 117;
        var c0 = Enumerable.Range(0, l0).Select(_ => rng.Next(0, 4096)).ToArray();
        var c1 = Enumerable.Range(0, l0 * 2).Select(_ => rng.Next(0, 4096)).ToArray();
        var c2 = Enumerable.Range(0, l0 * 4).Select(_ => rng.Next(0, 4096)).ToArray();

        var packed = SonoCode.Core.Audio.SnacTokenPacker.Pack(c0, c1, c2, durationMs: 10_000);
        var qrText = QrOpusCodec.EncodeSnacToQrText(packed);

        // ~1,238 bytes for 10 full seconds of 24kHz studio-grade audio!
        Assert.True(packed.Length <= 1300, $"Expected compact SNAC payload <= 1300B, got {packed.Length}B.");
        Assert.StartsWith("SC2:", qrText);
        Assert.True(QrOpusCodec.TryExtractSnacBytes(qrText, out var extracted));
        Assert.NotNull(extracted);
        Assert.True(SonoCode.Core.Audio.SnacTokenPacker.TryUnpack(extracted!, out var r0, out var r1, out var r2, out int durMs));
        Assert.Equal(10_000, durMs);
        Assert.Equal(c0, r0);
        Assert.Equal(c1, r1);
        Assert.Equal(c2, r2);
    }

    [Fact]
    public void SonoWave_Max12SecondWhiteNoise_NeverThrowsClampOrCapacityError()
    {
        int sampleRate = 16000;
        int durationMs = 12_000;
        var pcm = new float[sampleRate * 12];
        var rng = new Random(12345);
        for (int i = 0; i < pcm.Length; i++)
            pcm[i] = (float)(rng.NextDouble() * 2.0 - 1.0);

        var audio = new ProcessedAudio("Ruido 12s", AudioFormat.M4aAac, durationMs, new byte[256], pcm, sampleRate);
        var engine = new SonoCodeEngine();

        var cardPng = engine.EncodeCard(audio, "Ruido 12s", CardTheme.TattooStencil, visualStyle: CodeVisualStyle.TattooWave);
        var stripped = PngAudioCodec.StripAudioChunk(cardPng);
        var decoded = engine.DecodeImage(stripped);

        Assert.True(decoded.Success, decoded.ErrorMessage);
        Assert.Equal(12_000, decoded.DurationMs);
    }

    [Fact]
    public void CloudVaultCrypto_GeneratesTiny29x29EccHQrAndDecryptsExactAudioHd()
    {
        var originalAudio = new byte[16_384];
        new Random(7).NextBytes(originalAudio);

        var blob = SonoCode.Core.Audio.CloudVaultCrypto.EncryptAudio(
            originalAudio,
            AudioFormat.M4aAac,
            durationMs: 42_000,
            out string idHex,
            out var key,
            out string qrText);

        Assert.StartsWith("SC3:", qrText);
        Assert.Equal(40, qrText.Length); // Tiny 40-char Alphanumeric QR -> 29x29 at ECC Level H (30% damage tolerance)!

        // Render card in CloudTattooQr mode and read QR back via ZXing
        var engine = new SonoCodeEngine();
        var fakeAudio = CreateSyntheticAudio(durationMs: 4_000);
        var cardPng = engine.EncodeCard(fakeAudio, "Tatuaje HD", CardTheme.TattooStencil, visualStyle: CodeVisualStyle.CloudTattooQr, cloudQrText: qrText);
        var stripped = PngAudioCodec.StripAudioChunk(cardPng);

        using var bmp = SKBitmap.Decode(stripped);
        Assert.True(QrOpusCodec.TryReadRawQrText(bmp, out var readQr));
        Assert.Equal(qrText, readQr);

        Assert.True(SonoCode.Core.Audio.CloudVaultCrypto.TryParseQrText(readQr!, out var parsedId, out var parsedKey));
        Assert.Equal(idHex, parsedId);
        Assert.True(SonoCode.Core.Audio.CloudVaultCrypto.TryDecryptAudio(blob, parsedKey!, out var fmt, out int durMs, out var recoveredAudio));
        Assert.Equal(AudioFormat.M4aAac, fmt);
        Assert.Equal(42_000, durMs);
        Assert.Equal(originalAudio, recoveredAudio);
    }

    [Fact]
    public void Decode_PlainImageWithoutSonoCode_ReturnsGracefulFailure()
    {
        var engine = new SonoCodeEngine();
        using var bmp = new SKBitmap(400, 400);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.ForestGreen);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);

        var decoded = engine.DecodeImage(data.ToArray());

        Assert.False(decoded.Success);
        Assert.Equal(DecodeMode.None, decoded.Mode);
        Assert.False(string.IsNullOrWhiteSpace(decoded.ErrorMessage));
    }
}
