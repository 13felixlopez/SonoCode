using System.Buffers.Binary;
using System.IO.Compression;

namespace SonoCode.Core.Audio;

/// <summary>
/// Packs and unpacks SNAC 24kHz multi-scale discrete tokens (3 levels: L0, 2*L0, 4*L0; 12-bit values 0..4095)
/// into an ultra-compact binary stream (~123 bytes/sec -> 5x smaller than Opus for 24kHz studio-grade neural audio).
/// </summary>
public static class SnacTokenPacker
{
    public const int SnacSampleRate = 24000;
    public const int SnacHopSamples = 2048; // 512 * 4 = 85.33 ms per Level-0 frame
    public const int CodebookSize = 4096;   // 12 bits per token

    private static readonly byte[] Magic = [(byte)'S', (byte)'N', (byte)'A', (byte)'C'];
    private const byte Version = 1;

    public static byte[] Pack(int[] codes0, int[] codes1, int[] codes2, int durationMs)
    {
        ArgumentNullException.ThrowIfNull(codes0);
        ArgumentNullException.ThrowIfNull(codes1);
        ArgumentNullException.ThrowIfNull(codes2);

        int l0 = codes0.Length;
        if (l0 == 0 || codes1.Length != l0 * 2 || codes2.Length != l0 * 4)
            throw new ArgumentException("Las longitudes de los niveles SNAC deben cumplir L1 = 2*L0 y L2 = 4*L0.");

        int totalTokens = l0 * 7;
        var packed12 = new byte[(totalTokens * 12 + 7) / 8];
        int bitPos = 0;

        WriteTokens12(codes0, packed12, ref bitPos);
        WriteTokens12(codes1, packed12, ref bitPos);
        WriteTokens12(codes2, packed12, ref bitPos);

        // Try Deflate; only use it if it actually shrinks the 12-bit packed stream
        byte[] deflated;
        using (var ms = new MemoryStream())
        {
            using (var ds = new DeflateStream(ms, CompressionLevel.SmallestSize, leaveOpen: true))
                ds.Write(packed12, 0, packed12.Length);
            deflated = ms.ToArray();
        }

        bool useDeflate = deflated.Length < packed12.Length;
        byte[] body = useDeflate ? deflated : packed12;

        // Header: 4 magic + 1 version + 2 dur/10 + 2 L0 + 1 flags = 10 bytes
        var result = new byte[10 + body.Length];
        Magic.CopyTo(result, 0);
        result[4] = Version;
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(5, 2), (ushort)Math.Clamp((int)Math.Round(durationMs / 10.0), 1, 9000));
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(7, 2), (ushort)l0);
        result[9] = useDeflate ? (byte)1 : (byte)0;
        Buffer.BlockCopy(body, 0, result, 10, body.Length);
        return result;
    }

    public static bool TryUnpack(
        byte[] snacBytes,
        out int[]? codes0,
        out int[]? codes1,
        out int[]? codes2,
        out int durationMs)
    {
        codes0 = codes1 = codes2 = null;
        durationMs = 0;

        if (snacBytes is null || snacBytes.Length < 12)
            return false;

        if (!snacBytes.AsSpan(0, 4).SequenceEqual(Magic) || snacBytes[4] != Version)
            return false;

        durationMs = BinaryPrimitives.ReadUInt16LittleEndian(snacBytes.AsSpan(5, 2)) * 10;
        int l0 = BinaryPrimitives.ReadUInt16LittleEndian(snacBytes.AsSpan(7, 2));
        bool isDeflated = (snacBytes[9] & 1) != 0;

        if (l0 < 1 || l0 > 500)
            return false;

        int expectedPackedBytes = (l0 * 7 * 12 + 7) / 8;
        byte[] packed12;

        if (isDeflated)
        {
            try
            {
                using var inputMs = new MemoryStream(snacBytes, 10, snacBytes.Length - 10);
                using var ds = new DeflateStream(inputMs, CompressionMode.Decompress);
                using var outMs = new MemoryStream();
                ds.CopyTo(outMs);
                packed12 = outMs.ToArray();
            }
            catch
            {
                return false;
            }
        }
        else
        {
            packed12 = snacBytes[10..];
        }

        if (packed12.Length < expectedPackedBytes)
            return false;

        int bitPos = 0;
        codes0 = ReadTokens12(packed12, l0, ref bitPos);
        codes1 = ReadTokens12(packed12, l0 * 2, ref bitPos);
        codes2 = ReadTokens12(packed12, l0 * 4, ref bitPos);
        return true;
    }

    private static void WriteTokens12(int[] tokens, byte[] buffer, ref int bitPos)
    {
        for (int i = 0; i < tokens.Length; i++)
        {
            int val = Math.Clamp(tokens[i], 0, CodebookSize - 1);
            for (int b = 11; b >= 0; b--)
            {
                if (((val >> b) & 1) != 0)
                    buffer[bitPos >> 3] |= (byte)(1 << (7 - (bitPos & 7)));
                bitPos++;
            }
        }
    }

    private static int[] ReadTokens12(byte[] buffer, int count, ref int bitPos)
    {
        var tokens = new int[count];
        for (int i = 0; i < count; i++)
        {
            int val = 0;
            for (int b = 0; b < 12; b++)
            {
                int bit = (buffer[bitPos >> 3] >> (7 - (bitPos & 7))) & 1;
                val = (val << 1) | bit;
                bitPos++;
            }
            tokens[i] = val;
        }
        return tokens;
    }
}
