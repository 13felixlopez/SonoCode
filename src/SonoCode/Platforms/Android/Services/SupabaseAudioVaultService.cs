using System.Net.Http.Headers;
using SonoCode.Core.Audio;
using SonoCode.Core.Interfaces;
using SonoCode.Core.Models;

namespace SonoCode.Platforms.Android.Services;

/// <summary>
/// Hybrid Supabase Storage (100% free tier, NO credit card required, 1 GB free) + Local Offline Vault
/// with Zero-Knowledge AES-128-GCM encryption.
/// - Local vault: FileSystem.AppDataDirectory/vault/{id}.enc (instant offline playback on this phone).
/// - Cloud sync: Supabase Storage REST API (bucket "sonocode").
///   Only encrypted blobs are uploaded; nobody can listen to the audio without the AES-128 key inside the tattoo QR.
/// - First scan on any other phone downloads once from Supabase and caches locally -> 100% offline forever after!
/// </summary>
public sealed class SupabaseAudioVaultService : IAudioVaultService
{
    private const string UrlPrefKey = "SonoCode_SupabaseUrl";
    private const string KeyPrefKey = "SonoCode_SupabaseAnonKey";
    private const string BucketName = "sonocode";

    /// <summary>
    /// Default Supabase Storage credentials (publishable key; audio is always AES-128-GCM encrypted on-device).
    /// Users can also override them inside the app via the "Supabase" button.
    /// </summary>
    public const string DefaultProjectUrl = "https://hvoncszdqxigscewgpxd.supabase.co";
    public const string DefaultAnonKey = "sb_publishable_9NLD1MwjlzdyTho9kt8NKA_XKPNoJVF";

    private readonly string _vaultDir;
    private readonly HttpClient _http;

    public string ProjectUrl => NormalizeUrl(Preferences.Default.Get(UrlPrefKey, DefaultProjectUrl));
    public string AnonKey => (Preferences.Default.Get(KeyPrefKey, DefaultAnonKey) ?? string.Empty).Trim();
    public bool IsCloudConfigured => !string.IsNullOrWhiteSpace(ProjectUrl) && !string.IsNullOrWhiteSpace(AnonKey);

    public SupabaseAudioVaultService()
    {
        _vaultDir = Path.Combine(FileSystem.AppDataDirectory, "vault");
        Directory.CreateDirectory(_vaultDir);
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    }

    public void SetCloudCredentials(string projectUrl, string anonKey)
    {
        Preferences.Default.Set(UrlPrefKey, NormalizeUrl(projectUrl));
        Preferences.Default.Set(KeyPrefKey, (anonKey ?? string.Empty).Trim());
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

        bool uploaded = await CommitEncryptedBlobAsync(idHex, encryptedBlob, cancellationToken);
        return new VaultSaveResult(
            qrText,
            idHex,
            UploadedToCloud: uploaded,
            StatusNote: uploaded
                ? "Audio sincronizado y listo para escanear en cualquier dispositivo."
                : "Audio guardado localmente en este dispositivo.");
    }

    public async Task<bool> CommitEncryptedBlobAsync(
        string idHex,
        byte[] encryptedBlob,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(idHex) || encryptedBlob is null || encryptedBlob.Length == 0)
            return false;

        // 1) Always save to local offline vault immediately
        var localPath = GetLocalPath(idHex);
        await File.WriteAllBytesAsync(localPath, encryptedBlob, cancellationToken);

        // 2) Upload encrypted blob to cloud storage if configured and online
        var url = ProjectUrl;
        var key = AnonKey;
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(key))
            return false;

        if (Connectivity.Current.NetworkAccess != NetworkAccess.Internet)
            return false;

        try
        {
            var uploadUrl = $"{url}/storage/v1/object/{BucketName}/{idHex}.enc";
            using var req = new HttpRequestMessage(HttpMethod.Post, uploadUrl);
            req.Headers.Add("apikey", key);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            req.Headers.Add("x-upsert", "true");
            req.Content = new ByteArrayContent(encryptedBlob);
            req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

            using var resp = await _http.SendAsync(req, cancellationToken);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public async Task<VaultFetchResult> ResolveQrAsync(string qrText, CancellationToken cancellationToken = default)
    {
        if (!CloudVaultCrypto.TryParseQrText(qrText, out string idHex, out var aesKey) || aesKey is null)
            return new VaultFetchResult(false, AudioFormat.Unknown, 0, null, false, "Código QR SonoCode inválido.");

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

        // 2) Not in local cache yet -> download once and cache locally
        var url = ProjectUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            return new VaultFetchResult(
                false, AudioFormat.Unknown, 0, null, false,
                "Este código aún no está disponible en este dispositivo.");
        }

        if (Connectivity.Current.NetworkAccess != NetworkAccess.Internet)
        {
            return new VaultFetchResult(
                false, AudioFormat.Unknown, 0, null, false,
                "Conéctate a internet la primera vez que escanees este código; luego funcionará sin conexión.");
        }

        try
        {
            var downloadUrl = $"{url}/storage/v1/object/public/{BucketName}/{idHex}.enc";
            using var resp = await _http.GetAsync(downloadUrl, cancellationToken);
            if (!resp.IsSuccessStatusCode)
            {
                return new VaultFetchResult(
                    false, AudioFormat.Unknown, 0, null, false,
                    "No se encontró el audio de este código. Asegúrate de haberlo guardado o compartido antes.");
            }

            var remoteBlob = await resp.Content.ReadAsByteArrayAsync(cancellationToken);
            if (!CloudVaultCrypto.TryDecryptAudio(remoteBlob, aesKey, out var fmt, out int durMs, out var audioBytes)
                || audioBytes is null)
            {
                return new VaultFetchResult(false, AudioFormat.Unknown, 0, null, false, "No se pudo abrir el audio de este código.");
            }

            // Cache encrypted blob locally so all future scans work 100% offline!
            await File.WriteAllBytesAsync(localPath, remoteBlob, cancellationToken);
            return new VaultFetchResult(true, fmt, durMs, audioBytes, FromOfflineCache: false);
        }
        catch
        {
            return new VaultFetchResult(false, AudioFormat.Unknown, 0, null, false, "No se pudo descargar el audio. Revisa tu conexión e intenta de nuevo.");
        }
    }

    private string GetLocalPath(string idHex) => Path.Combine(_vaultDir, $"{idHex}.enc");

    private static string NormalizeUrl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var s = raw.Trim().TrimEnd('/');
        if (!s.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !s.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            s = "https://" + s;
        return s;
    }
}
