using System.Buffers.Binary;
using System.Security.Cryptography;
using SonoCode.Core.Imaging;
using SonoCode.Core.Models;

namespace SonoCode.Core.Audio;

/// <summary>
/// Zero-knowledge AES-128-GCM encryption for SonoCode Cloud Vault ("SC3:..." QR codes).
/// - Every audio gets a random 8-byte ID + random 16-byte AES-128 key (24 bytes total).
/// - Encoded in Base45 Alphanumeric Mode: "SC3:" + 36 chars = 40 chars total!
/// - Fits in a tiny, super-clean 29x29 ISO QR code at ECC Level H (30% damage tolerance — ideal for tattoos!).
/// - Even Firebase Storage only ever sees encrypted bytes; only someone scanning the physical tattoo has the key.
/// </summary>
public static class CloudVaultCrypto
{
    public const string QrPrefix = "SC3:";
    public const int IdLengthBytes = 8;
    public const int KeyLengthBytes = 16;
    private const int NonceLengthBytes = 12;
    private const int TagLengthBytes = 16;
    private static readonly byte[] BlobMagic = [(byte)'S', (byte)'C', (byte)'E', (byte)'1'];

    public static byte[] EncryptAudio(
        byte[] audioBytes,
        AudioFormat format,
        int durationMs,
        out string idHex,
        out byte[] aesKey,
        out string qrText)
    {
        ArgumentNullException.ThrowIfNull(audioBytes);
        if (audioBytes.Length == 0)
            throw new ArgumentException("Audio vacío.", nameof(audioBytes));

        var idBytes = RandomNumberGenerator.GetBytes(IdLengthBytes);
        aesKey = RandomNumberGenerator.GetBytes(KeyLengthBytes);
        var nonce = RandomNumberGenerator.GetBytes(NonceLengthBytes);

        // Plaintext = [1B format][4B durationMs LE][audioBytes...]
        var plaintext = new byte[5 + audioBytes.Length];
        plaintext[0] = (byte)format;
        BinaryPrimitives.WriteInt32LittleEndian(plaintext.AsSpan(1, 4), durationMs);
        Buffer.BlockCopy(audioBytes, 0, plaintext, 5, audioBytes.Length);

        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[TagLengthBytes];

        using (var aes = new AesGcm(aesKey, TagLengthBytes))
        {
            aes.Encrypt(nonce, plaintext, ciphertext, tag, BlobMagic);
        }

        // Encrypted blob = [4B magic][12B nonce][16B tag][ciphertext...]
        var blob = new byte[4 + NonceLengthBytes + TagLengthBytes + ciphertext.Length];
        BlobMagic.CopyTo(blob, 0);
        Buffer.BlockCopy(nonce, 0, blob, 4, NonceLengthBytes);
        Buffer.BlockCopy(tag, 0, blob, 4 + NonceLengthBytes, TagLengthBytes);
        Buffer.BlockCopy(ciphertext, 0, blob, 4 + NonceLengthBytes + TagLengthBytes, ciphertext.Length);

        idHex = Convert.ToHexString(idBytes).ToLowerInvariant();
        qrText = EncodeQrText(idBytes, aesKey);
        return blob;
    }

    public static bool TryDecryptAudio(
        byte[] encryptedBlob,
        byte[] aesKey,
        out AudioFormat format,
        out int durationMs,
        out byte[]? audioBytes)
    {
        format = AudioFormat.Unknown;
        durationMs = 0;
        audioBytes = null;

        if (encryptedBlob is null || aesKey is null || aesKey.Length != KeyLengthBytes)
            return false;

        int headerLen = 4 + NonceLengthBytes + TagLengthBytes;
        if (encryptedBlob.Length <= headerLen + 5)
            return false;

        if (!encryptedBlob.AsSpan(0, 4).SequenceEqual(BlobMagic))
            return false;

        var nonce = encryptedBlob.AsSpan(4, NonceLengthBytes);
        var tag = encryptedBlob.AsSpan(4 + NonceLengthBytes, TagLengthBytes);
        var ciphertext = encryptedBlob.AsSpan(headerLen);
        var plaintext = new byte[ciphertext.Length];

        try
        {
            using var aes = new AesGcm(aesKey, TagLengthBytes);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, BlobMagic);
        }
        catch (CryptographicException)
        {
            return false;
        }

        format = (AudioFormat)plaintext[0];
        durationMs = BinaryPrimitives.ReadInt32LittleEndian(plaintext.AsSpan(1, 4));
        audioBytes = plaintext.AsSpan(5).ToArray();
        return audioBytes.Length > 0 && durationMs > 0;
    }

    public static string EncodeQrText(byte[] idBytes, byte[] aesKey)
    {
        var combined = new byte[IdLengthBytes + KeyLengthBytes];
        Buffer.BlockCopy(idBytes, 0, combined, 0, IdLengthBytes);
        Buffer.BlockCopy(aesKey, 0, combined, IdLengthBytes, KeyLengthBytes);
        return QrPrefix + Base45Codec.Encode(combined);
    }

    public static bool TryParseQrText(string qrText, out string idHex, out byte[]? aesKey)
    {
        idHex = string.Empty;
        aesKey = null;

        if (string.IsNullOrWhiteSpace(qrText))
            return false;

        var trimmed = qrText.Trim();
        if (!trimmed.StartsWith(QrPrefix, StringComparison.Ordinal))
            return false;

        if (!Base45Codec.TryDecode(trimmed[QrPrefix.Length..], out var combined)
            || combined is null
            || combined.Length != IdLengthBytes + KeyLengthBytes)
        {
            return false;
        }

        idHex = Convert.ToHexString(combined.AsSpan(0, IdLengthBytes)).ToLowerInvariant();
        aesKey = combined.AsSpan(IdLengthBytes, KeyLengthBytes).ToArray();
        return true;
    }
}
