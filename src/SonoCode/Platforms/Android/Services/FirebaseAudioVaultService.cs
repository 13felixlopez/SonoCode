using System.Net.Http.Headers;
using SonoCode.Core.Audio;
using SonoCode.Core.Interfaces;
using SonoCode.Core.Models;

namespace SonoCode.Platforms.Android.Services;

/// <summary>
/// Hybrid Firebase Storage + Local Offline Vault service with Zero-Knowledge AES-128-GCM encryption.
/// - Local vault: FileSystem.AppDataDirectory/vault/{id}.enc (instant offline playback on this phone).
/// - Cloud sync: Firebase Storage REST API (https://firebasestorage.googleapis.com/v0/b/{bucket}/o/...).
///   Only encrypted blobs are uploaded; Firebase cannot read or play the audio without the key in the tattoo QR.
/// - First scan on any other phone downloads once from Firebase and caches locally -> 100% offline forever after!
/// </summary>
public sealed class FirebaseAudioVaultService : IAudioVaultService
{
    private const string BucketPrefKey = "SonoCode_FirebaseStorageBucket";

    /// <summary>
    /// Optional default Firebase Storage bucket (e.g. "mi-proyecto.firebasestorage.app").
    /// Users can also configure or override it directly inside the app UI.
    /// </summary>
    public const string DefaultStorageBucket = "";

    private readonly string _vaultDir;
    private readonly HttpClient _http;

    public string StorageBucket => NormalizeBucket(Preferences.Default.Get(BucketPrefKey, DefaultStorageBucket));
    public bool IsCloudConfigured => !string.IsNullOrWhiteSpace(StorageBucket);

    public FirebaseAudioVaultService()
    {
        _vaultDir = Path.Combine(FileSystem.AppDataDirectory, "vault");
        Directory.CreateDirectory(_vaultDir);
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    }

    public void SetStorageBucket(string bucket)
    {
        var clean = NormalizeBucket(bucket);
        Preferences.Default.Set(BucketPrefKey, clean);
    }

    public async Task<VaultSaveResult> SaveAndUploadEncryptedAsync(
        byte[] audioBytes,
        AudioFormat format,
        int durationMs,
        CancellationToken cancellationToken = default)
    {
        // 1) Encrypt audio with random AES-128-GCM key (zero-knowledge)
        var encryptedBlob = CloudVaultCrypto.EncryptAudio(
            audioBytes, format, durationMs,
            out string idHex, out _, out string qrText);

        // 2) Always save to local offline vault immediately
        var localPath = GetLocalPath(idHex);
        await File.WriteAllBytesAsync(localPath, encryptedBlob, cancellationToken);

        // 3) Upload encrypted blob to Firebase Storage if bucket is configured and internet is available
        var bucket = StorageBucket;
        if (string.IsNullOrWhiteSpace(bucket))
        {
            return new VaultSaveResult(
                qrText,
                idHex,
                UploadedToCloud: false,
                StatusNote: "Guardado en bóveda local offline. Configura tu bucket de Firebase para compartir con otros celulares.");
        }

        if (Connectivity.Current.NetworkAccess != NetworkAccess.Internet)
        {
            return new VaultSaveResult(
                qrText,
                idHex,
                UploadedToCloud: false,
                StatusNote: "Sin internet: guardado en bóveda local offline (funciona ya en este teléfono).");
        }

        try
        {
            var uploadUrl = $"https://firebasestorage.googleapis.com/v0/b/{Uri.EscapeDataString(bucket)}/o?uploadType=media&name=sonocode%2F{idHex}.enc";
            using var content = new ByteArrayContent(encryptedBlob);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

            using var resp = await _http.PostAsync(uploadUrl, content, cancellationToken);
            if (resp.IsSuccessStatusCode)
            {
                return new VaultSaveResult(
                    qrText,
                    idHex,
                    UploadedToCloud: true,
                    StatusNote: "Audio HD cifrado y sincronizado en Firebase + caché local offline.");
            }

            return new VaultSaveResult(
                qrText,
                idHex,
                UploadedToCloud: false,
                StatusNote: $"Guardado en bóveda local (Firebase respondió {(int)resp.StatusCode} — verifica reglas de Storage).");
        }
        catch (Exception ex)
        {
            return new VaultSaveResult(
                qrText,
                idHex,
                UploadedToCloud: false,
                StatusNote: $"Guardado en bóveda local (error de red Firebase: {ex.Message}).");
        }
    }

    public async Task<VaultFetchResult> ResolveQrAsync(string qrText, CancellationToken cancellationToken = default)
    {
        if (!CloudVaultCrypto.TryParseQrText(qrText, out string idHex, out var aesKey) || aesKey is null)
            return new VaultFetchResult(false, AudioFormat.Unknown, 0, null, false, "Código QR SonoCode Cloud inválido.");

        // 1) Check local offline vault first (instant, 100% offline!)
        var localPath = GetLocalPath(idHex);
        if (File.Exists(localPath))
        {
            var cachedBlob = await File.ReadAllBytesAsync(localPath, cancellationToken);
            if (CloudVaultCrypto.TryDecryptAudio(cachedBlob, aesKey, out var fmt, out int durMs, out var audioBytes)
                && audioBytes is not null)
            {
                return new VaultFetchResult(true, fmt, durMs, audioBytes, FromOfflineCache: true);
            }
        }

        // 2) Not in local cache yet -> download once from Firebase Storage and cache locally
        var bucket = StorageBucket;
        if (string.IsNullOrWhiteSpace(bucket))
        {
            return new VaultFetchResult(
                false, AudioFormat.Unknown, 0, null, false,
                "Este tatuaje no está en la caché local y falta configurar el bucket de Firebase en la pestaña Crear.");
        }

        if (Connectivity.Current.NetworkAccess != NetworkAccess.Internet)
        {
            return new VaultFetchResult(
                false, AudioFormat.Unknown, 0, null, false,
                "Primera lectura de este tatuaje: conéctate a internet una vez para descargarlo en caché offline.");
        }

        try
        {
            var downloadUrl = $"https://firebasestorage.googleapis.com/v0/b/{Uri.EscapeDataString(bucket)}/o/sonocode%2F{idHex}.enc?alt=media";
            using var resp = await _http.GetAsync(downloadUrl, cancellationToken);
            if (!resp.IsSuccessStatusCode)
            {
                return new VaultFetchResult(
                    false, AudioFormat.Unknown, 0, null, false,
                    $"No se encontró el audio en Firebase (HTTP {(int)resp.StatusCode}).");
            }

            var remoteBlob = await resp.Content.ReadAsByteArrayAsync(cancellationToken);
            if (!CloudVaultCrypto.TryDecryptAudio(remoteBlob, aesKey, out var fmt, out int durMs, out var audioBytes)
                || audioBytes is null)
            {
                return new VaultFetchResult(false, AudioFormat.Unknown, 0, null, false, "El archivo descargado no coincide con la clave del tatuaje.");
            }

            // Cache encrypted blob locally so all future scans work 100% offline!
            await File.WriteAllBytesAsync(localPath, remoteBlob, cancellationToken);
            return new VaultFetchResult(true, fmt, durMs, audioBytes, FromOfflineCache: false);
        }
        catch (Exception ex)
        {
            return new VaultFetchResult(false, AudioFormat.Unknown, 0, null, false, $"Error al descargar desde Firebase: {ex.Message}");
        }
    }

    private string GetLocalPath(string idHex) => Path.Combine(_vaultDir, $"{idHex}.enc");

    private static string NormalizeBucket(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var s = raw.Trim();
        if (s.StartsWith("gs://", StringComparison.OrdinalIgnoreCase)) s = s[5..];
        if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) s = s[8..];
        int slash = s.IndexOf('/');
        if (slash > 0) s = s[..slash];
        return s.Trim();
    }
}
