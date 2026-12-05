namespace SonoCode.Core.Imaging;

/// <summary>
/// Pure C# Reed-Solomon GF(256) error correction (primitive polynomial 0x11D, same as QR codes)
/// with block interleaving so contiguous bursts of damage (screen glare, skin blemishes, blur)
/// are spread across multiple codewords and corrected cleanly.
/// </summary>
public static class ReedSolomonCodec
{
    private const int PrimitivePoly = 0x11D;
    private static readonly byte[] ExpTable = new byte[512];
    private static readonly byte[] LogTable = new byte[256];

    static ReedSolomonCodec()
    {
        int x = 1;
        for (int i = 0; i < 255; i++)
        {
            ExpTable[i] = (byte)x;
            LogTable[x] = (byte)i;
            x <<= 1;
            if ((x & 0x100) != 0)
                x ^= PrimitivePoly;
        }
        for (int i = 255; i < 512; i++)
            ExpTable[i] = ExpTable[i - 255];
    }

    private static byte Mul(byte a, byte b)
    {
        if (a == 0 || b == 0) return 0;
        return ExpTable[LogTable[a] + LogTable[b]];
    }

    private static byte Div(byte a, byte b)
    {
        if (b == 0) throw new DivideByZeroException();
        if (a == 0) return 0;
        return ExpTable[(LogTable[a] + 255 - LogTable[b]) % 255];
    }

    private static byte[] BuildGenerator(int eccLen)
    {
        byte[] g = [1];
        for (int i = 0; i < eccLen; i++)
        {
            byte root = ExpTable[i];
            var next = new byte[g.Length + 1];
            for (int j = 0; j < g.Length; j++)
            {
                next[j] ^= g[j];
                next[j + 1] ^= Mul(g[j], root);
            }
            g = next;
        }
        return g;
    }

    public static byte[] EncodeBlock(ReadOnlySpan<byte> data, int eccLen)
    {
        if (data.Length + eccLen > 255)
            throw new ArgumentOutOfRangeException(nameof(data), "RS(255) block cannot exceed 255 bytes.");

        var gen = BuildGenerator(eccLen);
        var codeword = new byte[data.Length + eccLen];
        data.CopyTo(codeword);

        for (int i = 0; i < data.Length; i++)
        {
            byte coef = codeword[i];
            if (coef == 0) continue;
            for (int j = 1; j < gen.Length; j++)
            {
                codeword[i + j] ^= Mul(gen[j], coef);
            }
        }

        // Restore systematic data bytes at the front (parity bytes remain at the end)
        data.CopyTo(codeword);
        return codeword;
    }

    public static bool TryDecodeBlock(ReadOnlySpan<byte> received, int eccLen, out byte[]? data)
    {
        data = null;
        int n = received.Length;
        int k = n - eccLen;
        if (k <= 0 || n > 255) return false;

        var msg = received.ToArray();

        // 1) Compute syndromes S_i = msg(alpha^i)
        var synd = new byte[eccLen];
        bool hasError = false;
        for (int i = 0; i < eccLen; i++)
        {
            byte s = 0;
            byte x = ExpTable[i];
            for (int j = 0; j < n; j++)
                s = (byte)(Mul(s, x) ^ msg[j]);
            synd[i] = s;
            if (s != 0) hasError = true;
        }

        if (!hasError)
        {
            data = msg[..k];
            return true;
        }

        // 2) Berlekamp-Massey to find error locator polynomial sigma(x)
        var sigma = new byte[eccLen + 1];
        var bPoly = new byte[eccLen + 1];
        sigma[0] = 1;
        bPoly[0] = 1;
        int l = 0;
        int m = 1;
        byte bVal = 1;

        for (int r = 0; r < eccLen; r++)
        {
            byte d = synd[r];
            for (int i = 1; i <= l; i++)
                d ^= Mul(sigma[i], synd[r - i]);

            if (d == 0)
            {
                m++;
            }
            else
            {
                var t = (byte[])sigma.Clone();
                byte factor = Div(d, bVal);
                for (int i = m; i <= eccLen; i++)
                    sigma[i] ^= Mul(factor, bPoly[i - m]);

                if (2 * l <= r)
                {
                    l = r + 1 - l;
                    bPoly = t;
                    bVal = d;
                    m = 1;
                }
                else
                {
                    m++;
                }
            }
        }

        int numErrors = l;
        if (numErrors > eccLen / 2)
            return false;

        // 3) Chien search to locate error positions
        var errorPos = new List<int>(numErrors);
        for (int i = 0; i < n; i++)
        {
            // Evaluate sigma(alpha^(-i)) where position in msg is (n - 1 - i)
            byte xInv = ExpTable[(255 - i) % 255];
            byte sum = sigma[0];
            byte xPow = xInv;
            for (int j = 1; j <= numErrors; j++)
            {
                sum ^= Mul(sigma[j], xPow);
                xPow = Mul(xPow, xInv);
            }
            if (sum == 0)
                errorPos.Add(n - 1 - i);
        }

        if (errorPos.Count != numErrors)
            return false;

        // 4) Error evaluator polynomial omega(x) = (synd(x) * sigma(x)) mod x^eccLen
        var omega = new byte[eccLen];
        for (int i = 0; i < eccLen; i++)
        {
            byte acc = 0;
            for (int j = 0; j <= Math.Min(i, numErrors); j++)
                acc ^= Mul(synd[i - j], sigma[j]);
            omega[i] = acc;
        }

        // 5) Forney algorithm to compute error magnitudes and correct msg
        foreach (int pos in errorPos)
        {
            int power = n - 1 - pos;
            byte xInv = ExpTable[(255 - power) % 255];

            // Evaluate omega(xInv)
            byte num = 0;
            byte xPow = 1;
            for (int i = 0; i < eccLen; i++)
            {
                num ^= Mul(omega[i], xPow);
                xPow = Mul(xPow, xInv);
            }

            // Formal derivative sigma'(xInv) in GF(2^8): odd terms only
            byte den = 0;
            xPow = 1;
            for (int i = 1; i <= numErrors; i += 2)
            {
                den ^= Mul(sigma[i], xPow);
                xPow = Mul(xPow, Mul(xInv, xInv));
            }

            if (den == 0)
                return false;

            byte xj = ExpTable[power % 255];
            byte magnitude = Mul(xj, Div(num, den));
            msg[pos] ^= magnitude;
        }

        // 6) Re-verify all syndromes are zero after correction
        for (int i = 0; i < eccLen; i++)
        {
            byte s = 0;
            byte x = ExpTable[i];
            for (int j = 0; j < n; j++)
                s = (byte)(Mul(s, x) ^ msg[j]);
            if (s != 0)
                return false;
        }

        data = msg[..k];
        return true;
    }

    /// <summary>
    /// Splits arbitrary-length payload into interleaved RS blocks with the given ECC bytes per block.
    /// </summary>
    public static byte[] EncodeInterleaved(ReadOnlySpan<byte> payload, int maxDataPerBlock = 160, int eccPerBlock = 36)
    {
        int blockCount = Math.Max(1, (payload.Length + maxDataPerBlock - 1) / maxDataPerBlock);
        var blocks = new byte[blockCount][];
        int baseLen = payload.Length / blockCount;
        int extra = payload.Length % blockCount;

        int offset = 0;
        int maxBlockLen = 0;
        for (int b = 0; b < blockCount; b++)
        {
            int len = baseLen + (b < extra ? 1 : 0);
            blocks[b] = EncodeBlock(payload.Slice(offset, len), eccPerBlock);
            offset += len;
            if (blocks[b].Length > maxBlockLen)
                maxBlockLen = blocks[b].Length;
        }

        // Interleave byte-by-byte across blocks
        var output = new byte[payload.Length + blockCount * eccPerBlock];
        int outIdx = 0;
        for (int col = 0; col < maxBlockLen; col++)
        {
            for (int b = 0; b < blockCount; b++)
            {
                if (col < blocks[b].Length)
                    output[outIdx++] = blocks[b][col];
            }
        }

        return output;
    }

    /// <summary>
    /// De-interleaves and error-corrects an encoded stream given the original payload length.
    /// </summary>
    public static bool TryDecodeInterleaved(
        ReadOnlySpan<byte> encoded,
        int expectedPayloadLen,
        out byte[]? payload,
        int maxDataPerBlock = 160,
        int eccPerBlock = 36)
    {
        payload = null;
        if (expectedPayloadLen <= 0)
            return false;

        int blockCount = Math.Max(1, (expectedPayloadLen + maxDataPerBlock - 1) / maxDataPerBlock);
        int expectedEncodedLen = expectedPayloadLen + blockCount * eccPerBlock;
        if (encoded.Length < expectedEncodedLen)
            return false;

        int baseLen = expectedPayloadLen / blockCount;
        int extra = expectedPayloadLen % blockCount;
        var blocks = new byte[blockCount][];
        int maxBlockLen = 0;
        for (int b = 0; b < blockCount; b++)
        {
            int blockLen = baseLen + (b < extra ? 1 : 0) + eccPerBlock;
            blocks[b] = new byte[blockLen];
            if (blockLen > maxBlockLen)
                maxBlockLen = blockLen;
        }

        int inIdx = 0;
        for (int col = 0; col < maxBlockLen; col++)
        {
            for (int b = 0; b < blockCount; b++)
            {
                if (col < blocks[b].Length)
                    blocks[b][col] = encoded[inIdx++];
            }
        }

        var result = new byte[expectedPayloadLen];
        int outOffset = 0;
        for (int b = 0; b < blockCount; b++)
        {
            if (!TryDecodeBlock(blocks[b], eccPerBlock, out var decodedBlock) || decodedBlock is null)
                return false;

            Buffer.BlockCopy(decodedBlock, 0, result, outOffset, decodedBlock.Length);
            outOffset += decodedBlock.Length;
        }

        payload = result;
        return true;
    }
}
