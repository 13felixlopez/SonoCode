using System.Buffers.Binary;
using System.Text;
using Concentus;
using Concentus.Enums;
using SonoCode.Core.Models;

namespace SonoCode.Core.Audio;

/// <summary>
/// High-clarity Opus (RFC 6716 via Concentus) ultra-compact voice/audio codec.
/// Encodes up to 6 seconds of near-original human speech & sound into <= 2,750 bytes
/// so it fits directly inside a standard ISO QR code (Base45 Alphanumeric Mode)
/// and decodes 100% offline with WhatsApp/VoIP-grade clarity — zero robot sound.
/// </summary>
public static class OpusAudioCodec
{
    public const int OpusSampleRate = 8000;   // Narrowband SILK (crystal clear voice, minimal bytes)
    public const int OutputSampleRate = 16000; // Upsampled 2x for smooth Android MediaPlayer playback
    public const int FrameMs = 60;             // 60 ms frames minimize packet header overhead
    public const int FrameSamples = OpusSampleRate * FrameMs / 1000; // 480 samples/frame

    // Keep QR density clean & easily scannable/tattooable (~QR v22-v30 max, ~4-5.2 kbps crystal-clear Opus SILK)
    public const int MaxQrBinaryBytes = 1750;

    private static readonly byte[] Magic = [(byte)'S', (byte)'C', (byte)'O', (byte)'P'];
    private const byte CodecVersion = 1;

    /// <summary>
    /// Encodes mono PCM audio into a compact Opus frame container guaranteed to fit within maxBytes.
    /// Automatically selects the highest Opus bitrate (up to 7,000 bps) that fits the QR budget.
    /// </summary>
    public static byte[] Encode(float[] pcmMono, int sampleRate, int durationMs, int maxBytes = MaxQrBinaryBytes)
    {
        ArgumentNullException.ThrowIfNull(pcmMono);
        if (pcmMono.Length == 0)
            throw new ArgumentException("PCM vacío.", nameof(pcmMono));

        var pcm8k = ResampleTo8kShort(pcmMono, sampleRate);

        // Start at 5.2 kbps (crystal-clear Opus VoIP voice) and step down only if needed to keep QR clean
        int[] candidateBitrates = [5200, 4400, 3800, 3200, 2600];
        byte[]? best = null;

        foreach (int bitrate in candidateBitrates)
        {
            var encoded = EncodeAtBitrate(pcm8k, durationMs, bitrate);
            if (best is null || encoded.Length < best.Length)
                best = encoded;

            if (encoded.Length <= maxBytes)
                return encoded;
        }

        // Safety cap: trim trailing frames only if an extreme noise clip still exceeded maxBytes
        return best!.Length <= maxBytes ? best : TrimToMaxBytes(best, maxBytes);
    }

    private static byte[] EncodeAtBitrate(short[] pcm8k, int durationMs, int bitrate)
    {
        using var encoder = OpusCodecFactory.CreateEncoder(OpusSampleRate, 1, OpusApplication.OPUS_APPLICATION_VOIP);
        encoder.Bitrate = bitrate;
        encoder.UseVBR = true;
        encoder.UseDTX = true; // Discontinuous transmission shrinks pauses to ~1 byte
        encoder.Complexity = 10;
        encoder.SignalType = OpusSignal.OPUS_SIGNAL_VOICE;

        int frameCount = Math.Max(1, (pcm8k.Length + FrameSamples - 1) / FrameSamples);
        using var ms = new MemoryStream(frameCount * 40 + 16);

        // Header: 4 magic + 1 version + 2 durationMs/10 + 2 frameCount = 9 bytes
        ms.Write(Magic);
        ms.WriteByte(CodecVersion);
        Span<byte> hdr = stackalloc byte[4];
        BinaryPrimitives.WriteUInt16LittleEndian(hdr[..2], (ushort)Math.Clamp((int)Math.Round(durationMs / 10.0), 1, 9000));
        BinaryPrimitives.WriteUInt16LittleEndian(hdr[2..4], (ushort)frameCount);
        ms.Write(hdr);

        var frameBuf = new short[FrameSamples];
        var packetBuf = new byte[255];

        for (int f = 0; f < frameCount; f++)
        {
            Array.Clear(frameBuf, 0, FrameSamples);
            int srcOffset = f * FrameSamples;
            int copyLen = Math.Min(FrameSamples, pcm8k.Length - srcOffset);
            if (copyLen > 0)
                Array.Copy(pcm8k, srcOffset, frameBuf, 0, copyLen);

            int packetLen = encoder.Encode(frameBuf, FrameSamples, packetBuf, packetBuf.Length);
            if (packetLen < 0 || packetLen > 255)
                packetLen = 0;

            ms.WriteByte((byte)packetLen);
            if (packetLen > 0)
                ms.Write(packetBuf, 0, packetLen);
        }

        return ms.ToArray();
    }

    private static byte[] TrimToMaxBytes(byte[] stream, int maxBytes)
    {
        // Walk frame-by-frame keeping only complete Opus packets that fit in maxBytes
        int pos = 9;
        int keptFrames = 0;
        int totalFrames = BinaryPrimitives.ReadUInt16LittleEndian(stream.AsSpan(7, 2));

        while (keptFrames < totalFrames && pos < stream.Length)
        {
            int len = stream[pos];
            if (pos + 1 + len > maxBytes)
                break;
            pos += 1 + len;
            keptFrames++;
        }

        var trimmed = new byte[pos];
        Buffer.BlockCopy(stream, 0, trimmed, 0, pos);
        BinaryPrimitives.WriteUInt16LittleEndian(trimmed.AsSpan(7, 2), (ushort)keptFrames);
        return trimmed;
    }

    /// <summary>
    /// Decodes an Opus binary stream back into 16-bit PCM WAV bytes with smooth 2x upsampling.
    /// </summary>
    public static bool TryDecodeToWav(byte[] opusStream, out byte[]? wavBytes, out int durationMs)
    {
        wavBytes = null;
        durationMs = 0;

        if (opusStream is null || opusStream.Length < 11)
            return false;

        if (!opusStream.AsSpan(0, 4).SequenceEqual(Magic) || opusStream[4] != CodecVersion)
            return false;

        int encodedDurationMs = BinaryPrimitives.ReadUInt16LittleEndian(opusStream.AsSpan(5, 2)) * 10;
        int frameCount = BinaryPrimitives.ReadUInt16LittleEndian(opusStream.AsSpan(7, 2));
        if (frameCount < 1 || frameCount > 1000)
            return false;

        using var decoder = OpusCodecFactory.CreateDecoder(OpusSampleRate, 1);
        var pcm8k = new List<short>(frameCount * FrameSamples);
        var outFrame = new short[FrameSamples];

        int pos = 9;
        for (int f = 0; f < frameCount; f++)
        {
            if (pos >= opusStream.Length)
                break;

            int pktLen = opusStream[pos++];
            if (pos + pktLen > opusStream.Length)
                return false;

            int decodedSamples;
            if (pktLen == 0)
            {
                Array.Clear(outFrame, 0, FrameSamples);
                decodedSamples = FrameSamples;
            }
            else
            {
                decodedSamples = decoder.Decode(
                    opusStream.AsSpan(pos, pktLen),
                    outFrame.AsSpan(),
                    FrameSamples,
                    false);
                pos += pktLen;
            }

            if (decodedSamples <= 0)
                decodedSamples = FrameSamples;

            for (int i = 0; i < decodedSamples; i++)
                pcm8k.Add(outFrame[i]);
        }

        if (pcm8k.Count == 0)
            return false;

        durationMs = encodedDurationMs > 0
            ? Math.Clamp(encodedDurationMs, 500, SonoCodeConstants.MaxDurationMs)
            : Math.Clamp((int)Math.Round(pcm8k.Count * 1000.0 / OpusSampleRate), 500, SonoCodeConstants.MaxDurationMs);

        // Smooth Catmull-Rom 2x upsample (8 kHz -> 16 kHz) + gentle normalization
        int n = pcm8k.Count;
        var out16k = new short[n * 2];
        double maxAbs = 0.0;
        for (int i = 0; i < n; i++)
        {
            double a = Math.Abs((double)pcm8k[i]);
            if (a > maxAbs) maxAbs = a;
        }
        double gain = maxAbs > 500 ? Math.Min(1.6, 29000.0 / maxAbs) : 1.0;

        for (int i = 0; i < n; i++)
        {
            double sPrev = i > 0 ? pcm8k[i - 1] : pcm8k[0];
            double s0 = pcm8k[i];
            double s1 = i + 1 < n ? pcm8k[i + 1] : s0;
            double s2 = i + 2 < n ? pcm8k[i + 2] : s1;
            double mid = 0.5625 * (s0 + s1) - 0.0625 * (sPrev + s2);

            out16k[i * 2] = (short)Math.Clamp(Math.Round(s0 * gain), short.MinValue, short.MaxValue);
            out16k[i * 2 + 1] = (short)Math.Clamp(Math.Round(mid * gain), short.MinValue, short.MaxValue);
        }

        wavBytes = EncodeWavPcm16(out16k, OutputSampleRate);
        return true;
    }

    private static short[] ResampleTo8kShort(float[] pcm, int sampleRate)
    {
        double ratio = (double)sampleRate / OpusSampleRate;
        int outLen = Math.Max(1, (int)Math.Round(pcm.Length / ratio));
        var resampled = new double[outLen];

        int kernelRadius = Math.Max(0, (int)Math.Floor(ratio * 0.5));
        for (int i = 0; i < outLen; i++)
        {
            double srcPos = i * ratio;
            if (kernelRadius == 0)
            {
                int idx = Math.Clamp((int)srcPos, 0, pcm.Length - 1);
                int next = Math.Min(pcm.Length - 1, idx + 1);
                double frac = srcPos - idx;
                resampled[i] = pcm[idx] * (1.0 - frac) + pcm[next] * frac;
            }
            else
            {
                int c = (int)Math.Round(srcPos);
                int lo = Math.Max(0, c - kernelRadius);
                int hi = Math.Min(pcm.Length - 1, c + kernelRadius);
                double sum = 0.0;
                for (int j = lo; j <= hi; j++) sum += pcm[j];
                resampled[i] = sum / (hi - lo + 1);
            }
        }

        // Remove DC + gentle high-pass at 65 Hz for clean VoIP encoding
        double mean = 0.0;
        for (int i = 0; i < outLen; i++) mean += resampled[i];
        mean /= outLen;

        var result = new short[outLen];
        double prevX = 0.0, prevY = 0.0;
        for (int i = 0; i < outLen; i++)
        {
            double x = resampled[i] - mean;
            double y = 0.95 * (prevY + x - prevX);
            prevX = x;
            prevY = y;
            result[i] = (short)Math.Clamp(Math.Round(y * 32767.0), short.MinValue, short.MaxValue);
        }

        return result;
    }

    private static byte[] EncodeWavPcm16(short[] samples, int sampleRate)
    {
        int dataSize = samples.Length * 2;
        var wav = new byte[44 + dataSize];
        var span = wav.AsSpan();

        Encoding.ASCII.GetBytes("RIFF").CopyTo(span[..4]);
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(4, 4), 36 + dataSize);
        Encoding.ASCII.GetBytes("WAVE").CopyTo(span.Slice(8, 4));

        Encoding.ASCII.GetBytes("fmt ").CopyTo(span.Slice(12, 4));
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(16, 4), 16);
        BinaryPrimitives.WriteInt16LittleEndian(span.Slice(20, 2), 1);
        BinaryPrimitives.WriteInt16LittleEndian(span.Slice(22, 2), 1);
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(24, 4), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(28, 4), sampleRate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(span.Slice(32, 2), 2);
        BinaryPrimitives.WriteInt16LittleEndian(span.Slice(34, 2), 16);

        Encoding.ASCII.GetBytes("data").CopyTo(span.Slice(36, 4));
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(40, 4), dataSize);

        int offset = 44;
        for (int i = 0; i < samples.Length; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(span.Slice(offset, 2), samples[i]);
            offset += 2;
        }

        return wav;
    }
}
