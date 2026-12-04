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
        var audio = CreateSyntheticAudio(durationMs: 12_000);

        var cardPng = engine.EncodeCard(audio, "Mi Grabación", theme);
        var decoded = engine.DecodeImage(cardPng);

        Assert.True(decoded.Success);
        Assert.Equal(DecodeMode.OriginalAudioHd, decoded.Mode);
        Assert.Equal(AudioFormat.M4aAac, decoded.AudioFormat);
        Assert.Equal(12_000, decoded.DurationMs);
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
        var audio = CreateSyntheticAudio(durationMs: 15_000, freqHz: 440f);

        var cardPng = engine.EncodeCard(audio, "Test Visual", theme);
        var screenshotPng = PngAudioCodec.StripAudioChunk(cardPng);

        var decoded = engine.DecodeImage(screenshotPng);

        Assert.True(decoded.Success, decoded.ErrorMessage);
        Assert.Equal(DecodeMode.VisualSpectralSynthesis, decoded.Mode);
        Assert.Equal(AudioFormat.Wav, decoded.AudioFormat);
        Assert.Equal(15_000, decoded.DurationMs);
        Assert.NotNull(decoded.AudioBytes);
        Assert.True(decoded.AudioBytes!.Length > 44);
    }

    [Fact]
    public void Decode_SimulatedCameraJpegWithBrightnessShift_RecoversVisualAudio()
    {
        var engine = new SonoCodeEngine();
        var audio = CreateSyntheticAudio(durationMs: 8_000, freqHz: 880f);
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
        Assert.Equal(8_000, decoded.DurationMs);
    }

    [Fact]
    public void Decode_TattooStencilOnSimulatedWarmSkinToneJpeg_RecoversVisualAudio()
    {
        var engine = new SonoCodeEngine();
        var audio = CreateSyntheticAudio(durationMs: 11_000, freqHz: 523.25f);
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
        Assert.Equal(11_000, decoded.DurationMs);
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
