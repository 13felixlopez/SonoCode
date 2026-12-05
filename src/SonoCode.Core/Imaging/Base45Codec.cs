using System.Text;

namespace SonoCode.Core.Imaging;

/// <summary>
/// RFC 9285 Base45 encoder/decoder.
/// Uses strictly the QR Alphanumeric character set (0-9, A-Z, space, $%*+-./:),
/// allowing QR codes to pack 2 bytes into 3 characters (16.5 bits vs 24 bits in Base64)
/// — storing up to 2,864 raw binary bytes inside a single standard ISO QR code!
/// </summary>
public static class Base45Codec
{
    private const string Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ $%*+-./:";
    private static readonly sbyte[] ReverseTable = BuildReverseTable();

    private static sbyte[] BuildReverseTable()
    {
        var table = new sbyte[128];
        Array.Fill(table, (sbyte)-1);
        for (int i = 0; i < Alphabet.Length; i++)
            table[Alphabet[i]] = (sbyte)i;
        return table;
    }

    public static string Encode(ReadOnlySpan<byte> data)
    {
        var sb = new StringBuilder((data.Length * 3 + 1) / 2);
        int i = 0;
        while (i + 1 < data.Length)
        {
            int x = (data[i] << 8) | data[i + 1];
            int e = x / (45 * 45);
            int rem = x % (45 * 45);
            int d = rem / 45;
            int c = rem % 45;

            sb.Append(Alphabet[c]);
            sb.Append(Alphabet[d]);
            sb.Append(Alphabet[e]);
            i += 2;
        }

        if (i < data.Length)
        {
            int x = data[i];
            int d = x / 45;
            int c = x % 45;
            sb.Append(Alphabet[c]);
            sb.Append(Alphabet[d]);
        }

        return sb.ToString();
    }

    public static bool TryDecode(string text, out byte[]? bytes)
    {
        bytes = null;
        if (string.IsNullOrEmpty(text))
            return false;

        int len = text.Length;
        if (len % 3 == 1)
            return false;

        var result = new List<byte>((len / 3) * 2 + 1);
        int i = 0;

        while (i + 2 < len)
        {
            int c = CharVal(text[i]);
            int d = CharVal(text[i + 1]);
            int e = CharVal(text[i + 2]);
            if (c < 0 || d < 0 || e < 0)
                return false;

            int x = c + d * 45 + e * 45 * 45;
            if (x > 65535)
                return false;

            result.Add((byte)(x >> 8));
            result.Add((byte)(x & 0xFF));
            i += 3;
        }

        if (i + 1 < len)
        {
            int c = CharVal(text[i]);
            int d = CharVal(text[i + 1]);
            if (c < 0 || d < 0)
                return false;

            int x = c + d * 45;
            if (x > 255)
                return false;

            result.Add((byte)x);
        }

        bytes = result.ToArray();
        return true;
    }

    private static int CharVal(char ch) => ch < 128 ? ReverseTable[ch] : -1;
}
