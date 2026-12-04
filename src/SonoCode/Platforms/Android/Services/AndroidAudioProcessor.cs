using System.Buffers.Binary;
using Android.Media;
using Java.Nio;
using SonoCode.Core.Interfaces;
using SonoCode.Core.Models;
using CoreAudioFormat = SonoCode.Core.Models.AudioFormat;

namespace SonoCode.Platforms.Android.Services;

public sealed class AndroidAudioProcessor : IAudioProcessor
{
    private const int TargetAnalysisSampleRate = 16000;
    private const int CompactAacBitrate = 32000; // 32 kbps mono (~360 KB for 90s)

    public Task<int> GetAudioDurationMsAsync(string filePath, CancellationToken cancellationToken = default)
    {
        return Task.Run(() => ReadDurationMs(filePath), cancellationToken);
    }

    public Task<ProcessedAudio> ProcessAudioFileAsync(
        string filePath,
        string? displayName = null,
        int? trimStartMs = null,
        int? trimEndMs = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() => ProcessInternal(filePath, displayName, trimStartMs, trimEndMs, cancellationToken), cancellationToken);
    }

    private static ProcessedAudio ProcessInternal(
        string filePath,
        string? displayName,
        int? trimStartMs,
        int? trimEndMs,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            throw new FileNotFoundException("No se encontró el archivo de audio seleccionado.", filePath);

        int totalDurationMs = ReadDurationMs(filePath);
        if (totalDurationMs <= 0)
            throw new InvalidDataException("No se pudo leer la duración del audio. Verifica que el archivo sea válido.");

        bool isTrimmed = trimStartMs.HasValue || trimEndMs.HasValue;
        int startMs = Math.Clamp(trimStartMs ?? 0, 0, Math.Max(0, totalDurationMs - 500));
        int endMs = Math.Clamp(trimEndMs ?? totalDurationMs, startMs + 500, totalDurationMs);
        int effectiveDurationMs = endMs - startMs;

        if (effectiveDurationMs > SonoCodeConstants.MaxDurationMs)
        {
            throw new InvalidOperationException(
                $"El fragmento seleccionado dura {effectiveDurationMs / 1000.0:0.0} segundos. El máximo permitido es {SonoCodeConstants.MaxDurationSeconds} segundos.");
        }

        ct.ThrowIfCancellationRequested();

        // Decode PCM mono (only the selected range if trimmed) downsampled to 16 kHz
        var (pcmMono, sampleRate) = DecodeToPcmMono(filePath, TargetAnalysisSampleRate, startMs, endMs, ct);
        if (pcmMono.Length == 0)
            throw new InvalidDataException("No se pudieron decodificar muestras de audio del fragmento seleccionado.");

        var originalBytes = File.ReadAllBytes(filePath);
        var detectedFormat = AudioFormatExtensions.FromFileName(displayName ?? filePath);
        if (detectedFormat == CoreAudioFormat.Unknown)
            detectedFormat = CoreAudioFormat.M4aAac;

        byte[] embedBytes;
        CoreAudioFormat embedFormat;

        // If NOT trimmed, already compact (<= 600 KB) and not raw WAV, embed original bytes directly
        if (!isTrimmed && originalBytes.Length <= SonoCodeConstants.MaxDirectEmbedBytes && detectedFormat != CoreAudioFormat.Wav)
        {
            embedBytes = originalBytes;
            embedFormat = detectedFormat;
        }
        else
        {
            // Compress the (possibly trimmed) PCM segment to compact AAC (.m4a)
            try
            {
                embedBytes = EncodePcmToM4aAac(pcmMono, sampleRate, ct);
                embedFormat = CoreAudioFormat.M4aAac;
            }
            catch
            {
                embedBytes = originalBytes;
                embedFormat = detectedFormat;
            }
        }

        var suggestedTitle = Path.GetFileNameWithoutExtension(displayName ?? filePath);
        if (string.IsNullOrWhiteSpace(suggestedTitle))
            suggestedTitle = "Mi Audio";

        return new ProcessedAudio(
            SuggestedTitle: suggestedTitle,
            Format: embedFormat,
            DurationMs: effectiveDurationMs,
            CompressedAudioBytes: embedBytes,
            PcmSamplesMono: pcmMono,
            PcmSampleRate: sampleRate);
    }

    private static int ReadDurationMs(string filePath)
    {
        using var retriever = new MediaMetadataRetriever();
        retriever.SetDataSource(filePath);
        var durationStr = retriever.ExtractMetadata(MetadataKey.Duration);
        return int.TryParse(durationStr, out int ms) ? ms : 0;
    }

    private static (float[] samples, int sampleRate) DecodeToPcmMono(
        string filePath,
        int targetRate,
        int startMs,
        int endMs,
        CancellationToken ct)
    {
        using var extractor = new MediaExtractor();
        extractor.SetDataSource(filePath);

        int audioTrackIndex = -1;
        MediaFormat? trackFormat = null;
        string? mime = null;

        for (int i = 0; i < extractor.TrackCount; i++)
        {
            var format = extractor.GetTrackFormat(i);
            var trackMime = format.GetString(MediaFormat.KeyMime);
            if (!string.IsNullOrEmpty(trackMime) && trackMime.StartsWith("audio/", StringComparison.OrdinalIgnoreCase))
            {
                audioTrackIndex = i;
                trackFormat = format;
                mime = trackMime;
                break;
            }
        }

        if (audioTrackIndex < 0 || trackFormat is null || string.IsNullOrEmpty(mime))
            throw new InvalidDataException("El archivo no contiene una pista de audio compatible.");

        extractor.SelectTrack(audioTrackIndex);
        long startUs = startMs * 1000L;
        long endUs = endMs * 1000L;
        if (startUs > 0)
        {
            extractor.SeekTo(startUs, MediaExtractorSeekTo.PreviousSync);
        }

        int srcSampleRate = trackFormat.ContainsKey(MediaFormat.KeySampleRate)
            ? trackFormat.GetInteger(MediaFormat.KeySampleRate)
            : 44100;
        int channelCount = trackFormat.ContainsKey(MediaFormat.KeyChannelCount)
            ? trackFormat.GetInteger(MediaFormat.KeyChannelCount)
            : 1;

        using var codec = MediaCodec.CreateDecoderByType(mime);
        codec.Configure(trackFormat, null, null, MediaCodecConfigFlags.None);
        codec.Start();

        var monoList = new List<float>(srcSampleRate * 10);
        using var bufferInfo = new MediaCodec.BufferInfo();
        bool inputDone = false;
        bool outputDone = false;

        try
        {
            while (!outputDone)
            {
                ct.ThrowIfCancellationRequested();

                if (!inputDone)
                {
                    int inIndex = codec.DequeueInputBuffer(10_000);
                    if (inIndex >= 0)
                    {
                        var inBuffer = codec.GetInputBuffer(inIndex);
                        if (inBuffer is not null)
                        {
                            int sampleSize = extractor.ReadSampleData(inBuffer, 0);
                            long pts = extractor.SampleTime;
                            if (sampleSize < 0 || (endUs > 0 && pts > endUs))
                            {
                                codec.QueueInputBuffer(inIndex, 0, 0, 0, MediaCodecBufferFlags.EndOfStream);
                                inputDone = true;
                            }
                            else
                            {
                                codec.QueueInputBuffer(inIndex, 0, sampleSize, pts, MediaCodecBufferFlags.None);
                                extractor.Advance();
                            }
                        }
                    }
                }

                int outIndex = codec.DequeueOutputBuffer(bufferInfo, 10_000);
                if (outIndex >= 0)
                {
                    var outBuffer = codec.GetOutputBuffer(outIndex);
                    if (outBuffer is not null && bufferInfo.Size > 0 &&
                        bufferInfo.PresentationTimeUs >= startUs - 50_000 &&
                        (endUs <= 0 || bufferInfo.PresentationTimeUs <= endUs + 50_000))
                    {
                        outBuffer.Position(bufferInfo.Offset);
                        var chunk = new byte[bufferInfo.Size];
                        outBuffer.Get(chunk, 0, bufferInfo.Size);

                        int sampleCount = chunk.Length / 2;
                        int frames = sampleCount / Math.Max(1, channelCount);
                        int bytePos = 0;

                        for (int f = 0; f < frames; f++)
                        {
                            float sum = 0f;
                            for (int ch = 0; ch < channelCount; ch++)
                            {
                                short pcm = BinaryPrimitives.ReadInt16LittleEndian(chunk.AsSpan(bytePos, 2));
                                sum += pcm / 32768f;
                                bytePos += 2;
                            }
                            monoList.Add(sum / channelCount);
                        }
                    }

                    codec.ReleaseOutputBuffer(outIndex, false);

                    if ((bufferInfo.Flags & MediaCodecBufferFlags.EndOfStream) != 0)
                        outputDone = true;
                }
                else if (outIndex == (int)MediaCodecInfoState.OutputFormatChanged)
                {
                    var outFormat = codec.OutputFormat;
                    if (outFormat.ContainsKey(MediaFormat.KeySampleRate))
                        srcSampleRate = outFormat.GetInteger(MediaFormat.KeySampleRate);
                    if (outFormat.ContainsKey(MediaFormat.KeyChannelCount))
                        channelCount = outFormat.GetInteger(MediaFormat.KeyChannelCount);
                }
            }
        }
        finally
        {
            codec.Stop();
        }

        if (srcSampleRate <= targetRate || monoList.Count == 0)
            return (monoList.ToArray(), srcSampleRate);

        // Simple linear resampling down to targetRate (16 kHz)
        double ratio = (double)srcSampleRate / targetRate;
        int outLen = Math.Max(1, (int)(monoList.Count / ratio));
        var resampled = new float[outLen];
        for (int i = 0; i < outLen; i++)
        {
            double pos = i * ratio;
            int idx = Math.Min((int)pos, monoList.Count - 1);
            resampled[i] = monoList[idx];
        }

        return (resampled, targetRate);
    }

    private static byte[] EncodePcmToM4aAac(float[] pcmMono, int sampleRate, CancellationToken ct)
    {
        var tempM4a = Path.Combine(FileSystem.CacheDirectory, $"sonocode_enc_{Guid.NewGuid():N}.m4a");

        try
        {
            var format = MediaFormat.CreateAudioFormat(MediaFormat.MimetypeAudioAac, sampleRate, 1);
            format.SetInteger(MediaFormat.KeyAacProfile, (int)MediaCodecProfileType.Aacobjectlc);
            format.SetInteger(MediaFormat.KeyBitRate, CompactAacBitrate);
            format.SetInteger(MediaFormat.KeyMaxInputSize, 16384);

            using var encoder = MediaCodec.CreateEncoderByType(MediaFormat.MimetypeAudioAac);
            encoder.Configure(format, null, null, MediaCodecConfigFlags.Encode);
            encoder.Start();

            using var muxer = new MediaMuxer(tempM4a, MuxerOutputType.Mpeg4);
            int muxerTrack = -1;
            bool muxerStarted = false;

            var pcmBytes = new byte[pcmMono.Length * 2];
            for (int i = 0; i < pcmMono.Length; i++)
            {
                short s = (short)Math.Round(Math.Clamp(pcmMono[i], -1f, 1f) * short.MaxValue);
                BinaryPrimitives.WriteInt16LittleEndian(pcmBytes.AsSpan(i * 2, 2), s);
            }

            int byteOffset = 0;
            bool inputDone = false;
            bool outputDone = false;
            using var bufferInfo = new MediaCodec.BufferInfo();

            try
            {
                while (!outputDone)
                {
                    ct.ThrowIfCancellationRequested();

                    if (!inputDone)
                    {
                        int inIndex = encoder.DequeueInputBuffer(10_000);
                        if (inIndex >= 0)
                        {
                            var inBuffer = encoder.GetInputBuffer(inIndex);
                            if (inBuffer is not null)
                            {
                                inBuffer.Clear();
                                int remaining = pcmBytes.Length - byteOffset;
                                if (remaining <= 0)
                                {
                                    long ptsUs = (long)pcmMono.Length * 1_000_000L / sampleRate;
                                    encoder.QueueInputBuffer(inIndex, 0, 0, ptsUs, MediaCodecBufferFlags.EndOfStream);
                                    inputDone = true;
                                }
                                else
                                {
                                    int toWrite = Math.Min(remaining, inBuffer.Capacity());
                                    inBuffer.Put(pcmBytes, byteOffset, toWrite);
                                    long ptsUs = (long)(byteOffset / 2) * 1_000_000L / sampleRate;
                                    encoder.QueueInputBuffer(inIndex, 0, toWrite, ptsUs, MediaCodecBufferFlags.None);
                                    byteOffset += toWrite;
                                }
                            }
                        }
                    }

                    int outIndex = encoder.DequeueOutputBuffer(bufferInfo, 10_000);
                    if (outIndex == (int)MediaCodecInfoState.OutputFormatChanged)
                    {
                        muxerTrack = muxer.AddTrack(encoder.OutputFormat);
                        muxer.Start();
                        muxerStarted = true;
                    }
                    else if (outIndex >= 0)
                    {
                        var outBuffer = encoder.GetOutputBuffer(outIndex);
                        if (outBuffer is not null && bufferInfo.Size > 0 && (bufferInfo.Flags & MediaCodecBufferFlags.CodecConfig) == 0 && muxerStarted)
                        {
                            outBuffer.Position(bufferInfo.Offset);
                            outBuffer.Limit(bufferInfo.Offset + bufferInfo.Size);
                            muxer.WriteSampleData(muxerTrack, outBuffer, bufferInfo);
                        }

                        encoder.ReleaseOutputBuffer(outIndex, false);
                        if ((bufferInfo.Flags & MediaCodecBufferFlags.EndOfStream) != 0)
                            outputDone = true;
                    }
                }
            }
            finally
            {
                encoder.Stop();
                if (muxerStarted)
                    muxer.Stop();
            }

            return File.ReadAllBytes(tempM4a);
        }
        finally
        {
            if (File.Exists(tempM4a))
                try { File.Delete(tempM4a); } catch { }
        }
    }
}
