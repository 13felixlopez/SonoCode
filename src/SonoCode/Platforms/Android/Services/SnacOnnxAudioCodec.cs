using System.Buffers.Binary;
using System.Text;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SonoCode.Core.Audio;
using SonoCode.Core.Interfaces;
using SonoCode.Core.Models;

namespace SonoCode.Platforms.Android.Services;

/// <summary>
/// On-device SNAC 24kHz Neural Audio Codec (0.98 kbps = ~123 bytes/sec!) powered by Microsoft.ML.OnnxRuntime.
/// - Downloads public MIT-licensed ONNX INT8 models once (~53 MB total) from HuggingFace when online.
/// - Once downloaded, encodes and decodes 24 kHz studio-quality voice & music 100% offline on the phone
///   with zero server uploads and ~5x smaller QR codes than Opus!
/// </summary>
public sealed class SnacOnnxAudioCodec : INeuralAudioCodec
{
    private const string EncoderUrl = "https://huggingface.co/onnx-community/snac_24khz-ONNX/resolve/main/onnx/encoder_model_int8.onnx";
    private const string DecoderUrl = "https://huggingface.co/onnx-community/snac_24khz-ONNX/resolve/main/onnx/decoder_model_int8.onnx";

    private readonly string _modelsDir;
    private readonly string _encoderPath;
    private readonly string _decoderPath;
    private readonly SemaphoreSlim _downloadGate = new(1, 1);
    private readonly object _sessionLock = new();

    private InferenceSession? _encoderSession;
    private InferenceSession? _decoderSession;
    private bool _disposed;

    public bool IsReady => File.Exists(_encoderPath) && File.Exists(_decoderPath);
    public bool IsDownloading { get; private set; }
    public string StatusLabel => IsReady
        ? "IA Neural SNAC 24kHz activa (100% offline • QR ultra-compacto)"
        : IsDownloading
            ? "Descargando IA Neural SNAC 24kHz (~53 MB)..."
            : "IA Neural SNAC 24kHz no activada (usa Opus offline)";

    public SnacOnnxAudioCodec()
    {
        _modelsDir = Path.Combine(FileSystem.AppDataDirectory, "models", "snac24k");
        Directory.CreateDirectory(_modelsDir);
        _encoderPath = Path.Combine(_modelsDir, "encoder_model_int8.onnx");
        _decoderPath = Path.Combine(_modelsDir, "decoder_model_int8.onnx");
    }

    public async Task<bool> EnsureModelsReadyAsync(IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        if (IsReady)
            return true;

        await _downloadGate.WaitAsync(cancellationToken);
        try
        {
            if (IsReady)
                return true;

            if (Connectivity.Current.NetworkAccess != NetworkAccess.Internet)
            {
                progress?.Report("Sin internet para descargar la IA SNAC. Usando modo Opus offline.");
                return false;
            }

            IsDownloading = true;
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };

            if (!File.Exists(_encoderPath))
            {
                progress?.Report("Descargando codificador IA SNAC (1/2 • 7.5 MB)...");
                await DownloadFileAtomicAsync(http, EncoderUrl, _encoderPath, "Codificador IA", progress, cancellationToken);
            }

            if (!File.Exists(_decoderPath))
            {
                progress?.Report("Descargando decodificador IA SNAC (2/2 • 45.6 MB)...");
                await DownloadFileAtomicAsync(http, DecoderUrl, _decoderPath, "Decodificador IA", progress, cancellationToken);
            }

            progress?.Report("IA Neural SNAC 24kHz lista (ahora funciona 100% offline).");
            return IsReady;
        }
        catch (Exception ex)
        {
            progress?.Report($"No se pudo descargar la IA SNAC: {ex.Message}");
            return false;
        }
        finally
        {
            IsDownloading = false;
            _downloadGate.Release();
        }
    }

    public Task<byte[]?> EncodeToSnacBytesAsync(float[] pcmMono, int sampleRate, int durationMs, CancellationToken cancellationToken = default)
    {
        if (!IsReady || pcmMono is null || pcmMono.Length == 0)
            return Task.FromResult<byte[]?>(null);

        return Task.Run<byte[]?>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            var session = GetOrCreateEncoderSession();
            if (session is null)
                return null;

            // Resample mono audio to 24 kHz and pad to multiple of 2048 samples
            var pcm24k = ResampleLinear(pcmMono, sampleRate, SnacTokenPacker.SnacSampleRate);
            int paddedLen = ((pcm24k.Length + SnacTokenPacker.SnacHopSamples - 1) / SnacTokenPacker.SnacHopSamples)
                            * SnacTokenPacker.SnacHopSamples;
            var padded = new float[paddedLen];
            Array.Copy(pcm24k, padded, pcm24k.Length);

            var inputName = session.InputMetadata.Keys.First();
            var inputMeta = session.InputMetadata[inputName];
            int[] shape = inputMeta.Dimensions.Length == 3
                ? [1, 1, paddedLen]
                : [1, paddedLen];

            var inputTensor = new DenseTensor<float>(padded, shape);
            var inputs = new List<NamedOnnxValue> { NamedOnnxValue.CreateFromTensor(inputName, inputTensor) };

            using var results = session.Run(inputs);
            var rawOutputs = results.Select(ExtractIntArray).Where(a => a.Length > 0).OrderBy(a => a.Length).ToList();
            if (rawOutputs.Count < 3)
                return null;

            var codes0 = rawOutputs[0];
            var codes1 = rawOutputs[1];
            var codes2 = rawOutputs[2];

            if (codes1.Length != codes0.Length * 2 || codes2.Length != codes0.Length * 4)
                return null;

            return SnacTokenPacker.Pack(codes0, codes1, codes2, durationMs);
        }, cancellationToken);
    }

    public Task<(byte[]? WavBytes, int DurationMs)> DecodeSnacBytesToWavAsync(byte[] snacBytes, CancellationToken cancellationToken = default)
    {
        if (!IsReady || snacBytes is null || snacBytes.Length < 12)
            return Task.FromResult<(byte[]?, int)>((null, 0));

        return Task.Run<(byte[]?, int)>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!SnacTokenPacker.TryUnpack(snacBytes, out var c0, out var c1, out var c2, out int durationMs)
                || c0 is null || c1 is null || c2 is null)
            {
                return (null, 0);
            }

            var session = GetOrCreateDecoderSession();
            if (session is null)
                return (null, 0);

            var inputNames = session.InputMetadata.Keys.ToList();
            if (inputNames.Count < 3)
                return (null, 0);

            int[][] levels = [c0, c1, c2];
            var inputs = new List<NamedOnnxValue>(3);

            for (int i = 0; i < 3; i++)
            {
                var name = inputNames[i];
                var meta = session.InputMetadata[name];
                var lvl = levels[i];

                if (meta.ElementDataType == TensorElementType.Int32)
                {
                    var t = new DenseTensor<int>(lvl, [1, lvl.Length]);
                    inputs.Add(NamedOnnxValue.CreateFromTensor(name, t));
                }
                else
                {
                    var longs = new long[lvl.Length];
                    for (int j = 0; j < lvl.Length; j++) longs[j] = lvl[j];
                    var t = new DenseTensor<long>(longs, [1, longs.Length]);
                    inputs.Add(NamedOnnxValue.CreateFromTensor(name, t));
                }
            }

            using var results = session.Run(inputs);
            var first = results.FirstOrDefault();
            if (first?.AsEnumerable<float>() is not IEnumerable<float> audioSeq)
                return (null, 0);

            var audio = audioSeq.ToArray();
            if (audio.Length == 0)
                return (null, 0);

            // Trim padded tail back to exact durationMs
            int targetSamples = Math.Clamp((int)((long)SnacTokenPacker.SnacSampleRate * durationMs / 1000L), 1000, audio.Length);
            var wav = EncodeWavPcm16(audio, targetSamples, SnacTokenPacker.SnacSampleRate);
            return (wav, Math.Clamp(durationMs, 500, SonoCodeConstants.MaxDurationMs));
        }, cancellationToken);
    }

    private InferenceSession? GetOrCreateEncoderSession()
    {
        if (_encoderSession is not null) return _encoderSession;
        lock (_sessionLock)
        {
            if (_encoderSession is not null) return _encoderSession;
            if (!File.Exists(_encoderPath)) return null;
            using var opts = CreateSessionOptions();
            _encoderSession = new InferenceSession(_encoderPath, opts);
            return _encoderSession;
        }
    }

    private InferenceSession? GetOrCreateDecoderSession()
    {
        if (_decoderSession is not null) return _decoderSession;
        lock (_sessionLock)
        {
            if (_decoderSession is not null) return _decoderSession;
            if (!File.Exists(_decoderPath)) return null;
            using var opts = CreateSessionOptions();
            _decoderSession = new InferenceSession(_decoderPath, opts);
            return _decoderSession;
        }
    }

    private static SessionOptions CreateSessionOptions() => new()
    {
        GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
        IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 2, 4)
    };

    private static int[] ExtractIntArray(DisposableNamedOnnxValue val)
    {
        if (val.ElementType == TensorElementType.Int64)
            return val.AsEnumerable<long>().Select(x => (int)x).ToArray();
        if (val.ElementType == TensorElementType.Int32)
            return val.AsEnumerable<int>().ToArray();
        return [];
    }

    private static async Task DownloadFileAtomicAsync(
        HttpClient http,
        string url,
        string destPath,
        string label,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        var tmpPath = destPath + ".tmp";
        if (File.Exists(tmpPath))
            File.Delete(tmpPath);

        using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();

        long totalBytes = resp.Content.Headers.ContentLength ?? -1;
        await using var src = await resp.Content.ReadAsStreamAsync(ct);
        await using (var dst = File.Create(tmpPath))
        {
            var buf = new byte[81920];
            long readTotal = 0;
            int lastPct = -1;
            int n;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                readTotal += n;
                if (totalBytes > 0)
                {
                    int pct = (int)(readTotal * 100L / totalBytes);
                    if (pct >= lastPct + 5 || pct == 100)
                    {
                        lastPct = pct;
                        progress?.Report($"{label}: {pct}% ({readTotal / (1024.0 * 1024.0):0.0} / {totalBytes / (1024.0 * 1024.0):0.0} MB)");
                    }
                }
            }
        }

        File.Move(tmpPath, destPath, overwrite: true);
    }

    private static float[] ResampleLinear(float[] pcm, int srcRate, int dstRate)
    {
        if (srcRate == dstRate) return pcm;
        double ratio = (double)srcRate / dstRate;
        int outLen = Math.Max(1, (int)Math.Round(pcm.Length / ratio));
        var output = new float[outLen];
        for (int i = 0; i < outLen; i++)
        {
            double pos = i * ratio;
            int idx = Math.Clamp((int)pos, 0, pcm.Length - 1);
            int next = Math.Min(pcm.Length - 1, idx + 1);
            float frac = (float)(pos - idx);
            output[i] = pcm[idx] * (1f - frac) + pcm[next] * frac;
        }
        return output;
    }

    private static byte[] EncodeWavPcm16(float[] samples, int count, int sampleRate)
    {
        float maxAbs = 0f;
        for (int i = 0; i < count; i++)
        {
            float a = MathF.Abs(samples[i]);
            if (a > maxAbs) maxAbs = a;
        }
        float scale = maxAbs > 1e-4f ? 0.92f / maxAbs : 1f;

        int dataSize = count * 2;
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
        for (int i = 0; i < count; i++)
        {
            short pcm = (short)Math.Clamp(MathF.Round(samples[i] * scale * 32767f), short.MinValue, short.MaxValue);
            BinaryPrimitives.WriteInt16LittleEndian(span.Slice(offset, 2), pcm);
            offset += 2;
        }

        return wav;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _encoderSession?.Dispose();
        _decoderSession?.Dispose();
        _downloadGate.Dispose();
    }
}
