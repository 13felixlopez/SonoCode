using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using SonoCode.Core.Models;

namespace SonoCode.Core.Imaging;

public static class PngAudioCodec
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] ChunkTypeBytes = Encoding.ASCII.GetBytes(SonoCodeConstants.PngChunkType);
    private static readonly uint[] CrcTable = BuildCrcTable();
    private const int HeaderSize = 4 + 1 + 1 + 4 + 4 + 8; // 22 bytes

    public static byte[] Embed(byte[] pngBytes, AudioPayload payload)
    {
        ArgumentNullException.ThrowIfNull(pngBytes);
        ArgumentNullException.ThrowIfNull(payload);

        if (!IsValidPng(pngBytes))
            throw new InvalidDataException("Los datos de entrada no son un archivo PNG válido.");

        if (payload.AudioBytes is null || payload.AudioBytes.Length == 0)
            throw new ArgumentException("El audio no puede estar vacío.", nameof(payload));

        if (payload.DurationMs <= 0 || payload.DurationMs > SonoCodeConstants.MaxDurationMs)
            throw new ArgumentOutOfRangeException(
                nameof(payload),
                $"La duración debe estar entre 1 ms y {SonoCodeConstants.MaxDurationMs} ms (90 segundos).");

        var chunkData = BuildPayloadData(payload);
        var chunkCrc = ComputeCrc32(ChunkTypeBytes, chunkData);

        using var output = new MemoryStream(pngBytes.Length + chunkData.Length + 12);
        output.Write(PngSignature, 0, PngSignature.Length);

        int offset = PngSignature.Length;
        bool inserted = false;

        while (offset + 12 <= pngBytes.Length)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(pngBytes.AsSpan(offset, 4));
            if (length < 0 || offset + 12 + length > pngBytes.Length)
                throw new InvalidDataException("Estructura de chunks PNG corrupta.");

            var typeSpan = pngBytes.AsSpan(offset + 4, 4);
            bool isIend = typeSpan.SequenceEqual("IEND"u8);
            bool isExistingSnda = typeSpan.SequenceEqual(ChunkTypeBytes);

            if (isIend && !inserted)
            {
                WriteChunk(output, ChunkTypeBytes, chunkData, chunkCrc);
                inserted = true;
            }

            if (!isExistingSnda)
            {
                output.Write(pngBytes, offset, 12 + length);
            }

            offset += 12 + length;

            if (isIend)
                break;
        }

        if (!inserted)
            throw new InvalidDataException("El archivo PNG no contiene un chunk IEND válido.");

        return output.ToArray();
    }

    public static AudioPayload? Extract(byte[] pngBytes, out string? error)
    {
        error = null;
        if (pngBytes is null || !IsValidPng(pngBytes))
        {
            error = "Archivo PNG no válido.";
            return null;
        }

        int offset = PngSignature.Length;
        while (offset + 12 <= pngBytes.Length)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(pngBytes.AsSpan(offset, 4));
            if (length < 0 || offset + 12 + length > pngBytes.Length)
            {
                error = "Estructura de chunks PNG corrupta.";
                return null;
            }

            var typeSpan = pngBytes.AsSpan(offset + 4, 4);
            var dataSpan = pngBytes.AsSpan(offset + 8, length);
            uint storedCrc = BinaryPrimitives.ReadUInt32BigEndian(pngBytes.AsSpan(offset + 8 + length, 4));

            if (typeSpan.SequenceEqual(ChunkTypeBytes))
            {
                uint computedCrc = ComputeCrc32(typeSpan, dataSpan);
                if (storedCrc != computedCrc)
                {
                    error = "El bloque de audio incrustado está dañado (error CRC).";
                    return null;
                }

                return ParsePayloadData(dataSpan, out error);
            }

            offset += 12 + length;
            if (typeSpan.SequenceEqual("IEND"u8))
                break;
        }

        return null; // Not found, no error (valid PNG without sNDa)
    }

    public static byte[] StripAudioChunk(byte[] pngBytes)
    {
        if (!IsValidPng(pngBytes))
            throw new InvalidDataException("Archivo PNG no válido.");

        using var output = new MemoryStream(pngBytes.Length);
        output.Write(PngSignature, 0, PngSignature.Length);

        int offset = PngSignature.Length;
        while (offset + 12 <= pngBytes.Length)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(pngBytes.AsSpan(offset, 4));
            if (length < 0 || offset + 12 + length > pngBytes.Length)
                break;

            var typeSpan = pngBytes.AsSpan(offset + 4, 4);
            if (!typeSpan.SequenceEqual(ChunkTypeBytes))
            {
                output.Write(pngBytes, offset, 12 + length);
            }

            offset += 12 + length;
            if (typeSpan.SequenceEqual("IEND"u8))
                break;
        }

        return output.ToArray();
    }

    private static byte[] BuildPayloadData(AudioPayload payload)
    {
        var data = new byte[HeaderSize + payload.AudioBytes.Length];
        var span = data.AsSpan();

        SonoCodeConstants.MagicBytes.CopyTo(span[..4]);
        span[4] = SonoCodeConstants.PayloadVersion;
        span[5] = (byte)payload.Format;
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(6, 4), (uint)payload.DurationMs);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(10, 4), (uint)payload.AudioBytes.Length);

        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(payload.AudioBytes, hash);
        hash[..8].CopyTo(span.Slice(14, 8));

        payload.AudioBytes.CopyTo(span[HeaderSize..]);
        return data;
    }

    private static AudioPayload? ParsePayloadData(ReadOnlySpan<byte> data, out string? error)
    {
        error = null;
        if (data.Length < HeaderSize)
        {
            error = "Cabecera de audio SonoCode incompleta.";
            return null;
        }

        if (!data[..4].SequenceEqual(SonoCodeConstants.MagicBytes))
        {
            error = "Firma de audio SonoCode inválida.";
            return null;
        }

        byte version = data[4];
        if (version != SonoCodeConstants.PayloadVersion)
        {
            error = $"Versión de formato SonoCode no soportada ({version}).";
            return null;
        }

        var format = (AudioFormat)data[5];
        uint durationMs = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(6, 4));
        uint audioLength = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(10, 4));

        if (durationMs == 0 || durationMs > SonoCodeConstants.MaxDurationMs)
        {
            error = "Duración de audio fuera de rango permitido.";
            return null;
        }

        if (audioLength == 0 || HeaderSize + audioLength != (uint)data.Length)
        {
            error = "Longitud del bloque de audio inconsistente.";
            return null;
        }

        var storedHashPrefix = data.Slice(14, 8);
        var audioBytes = data.Slice(HeaderSize, (int)audioLength).ToArray();

        Span<byte> computedHash = stackalloc byte[32];
        SHA256.HashData(audioBytes, computedHash);
        if (!computedHash[..8].SequenceEqual(storedHashPrefix))
        {
            error = "El audio incrustado está corrupto (error de integridad SHA-256).";
            return null;
        }

        return new AudioPayload(format, (int)durationMs, audioBytes);
    }

    private static void WriteChunk(Stream output, byte[] type, byte[] data, uint crc)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(buffer, data.Length);
        output.Write(buffer);
        output.Write(type, 0, 4);
        output.Write(data, 0, data.Length);
        BinaryPrimitives.WriteUInt32BigEndian(buffer, crc);
        output.Write(buffer);
    }

    private static bool IsValidPng(byte[] bytes) =>
        bytes.Length >= PngSignature.Length + 12 &&
        bytes.AsSpan(0, PngSignature.Length).SequenceEqual(PngSignature);

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }
            table[n] = c;
        }
        return table;
    }

    private static uint ComputeCrc32(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in type)
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        foreach (byte b in data)
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }
}
