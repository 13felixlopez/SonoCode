using SkiaSharp;
using SonoCode.Core.Imaging;
using SonoCode.Core.Models;
using Xunit;

namespace SonoCode.Tests;

public class PngAudioCodecTests
{
    private static byte[] CreateSamplePng()
    {
        using var bitmap = new SKBitmap(64, 64);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Navy);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    [Fact]
    public void EmbedAndExtract_ValidAudio_ReturnsIdenticalPayload()
    {
        var png = CreateSamplePng();
        var audioBytes = new byte[4096];
        Random.Shared.NextBytes(audioBytes);
        var payload = new AudioPayload(AudioFormat.M4aAac, 5_250, audioBytes);

        var embeddedPng = PngAudioCodec.Embed(png, payload);

        // Verify resulting PNG is still decodable by SkiaSharp
        using var decodedBitmap = SKBitmap.Decode(embeddedPng);
        Assert.NotNull(decodedBitmap);
        Assert.Equal(64, decodedBitmap.Width);

        var extracted = PngAudioCodec.Extract(embeddedPng, out var error);
        Assert.Null(error);
        Assert.NotNull(extracted);
        Assert.Equal(AudioFormat.M4aAac, extracted!.Format);
        Assert.Equal(5_250, extracted.DurationMs);
        Assert.Equal(audioBytes, extracted.AudioBytes);
    }

    [Fact]
    public void Extract_PngWithoutSndaChunk_ReturnsNullWithoutError()
    {
        var png = CreateSamplePng();
        var extracted = PngAudioCodec.Extract(png, out var error);

        Assert.Null(extracted);
        Assert.Null(error);
    }

    [Fact]
    public void Extract_CorruptedAudioByte_ReturnsNullWithError()
    {
        var png = CreateSamplePng();
        var payload = new AudioPayload(AudioFormat.Mp3, 4_000, [1, 2, 3, 4, 5, 6, 7, 8]);
        var embeddedPng = PngAudioCodec.Embed(png, payload);

        // Flip a byte inside the sNDa payload near the end (before IEND which is 12 bytes)
        embeddedPng[embeddedPng.Length - 18] ^= 0xFF;

        var extracted = PngAudioCodec.Extract(embeddedPng, out var error);
        Assert.Null(extracted);
        Assert.NotNull(error);
    }

    [Fact]
    public void Embed_DurationOverMaxLimit_ThrowsArgumentOutOfRange()
    {
        var png = CreateSamplePng();
        var payload = new AudioPayload(AudioFormat.Wav, SonoCodeConstants.MaxDurationMs + 1, [1, 2, 3]);

        Assert.Throws<ArgumentOutOfRangeException>(() => PngAudioCodec.Embed(png, payload));
    }

    [Fact]
    public void StripAudioChunk_RemovesSndaAndPreservesValidPng()
    {
        var png = CreateSamplePng();
        var payload = new AudioPayload(AudioFormat.Ogg, 5_000, [10, 20, 30, 40]);
        var embeddedPng = PngAudioCodec.Embed(png, payload);

        var stripped = PngAudioCodec.StripAudioChunk(embeddedPng);
        var extracted = PngAudioCodec.Extract(stripped, out var error);

        Assert.Null(extracted);
        Assert.Null(error);
        using var bmp = SKBitmap.Decode(stripped);
        Assert.NotNull(bmp);
    }
}
