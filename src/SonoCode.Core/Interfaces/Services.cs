using SonoCode.Core.Models;

namespace SonoCode.Core.Interfaces;

public interface IAudioProcessor
{
    Task<int> GetAudioDurationMsAsync(string filePath, CancellationToken cancellationToken = default);
    Task<ProcessedAudio> ProcessAudioFileAsync(
        string filePath,
        string? displayName = null,
        int? trimStartMs = null,
        int? trimEndMs = null,
        CancellationToken cancellationToken = default);
}

public interface IAudioPlayer : IDisposable
{
    bool IsPlaying { get; }
    TimeSpan Duration { get; }
    TimeSpan Position { get; }

    event EventHandler<TimeSpan>? PositionChanged;
    event EventHandler? PlaybackCompleted;
    event EventHandler<bool>? PlayingStateChanged;

    Task LoadAsync(byte[] audioBytes, AudioFormat format, CancellationToken cancellationToken = default);
    Task LoadFileAsync(string filePath, CancellationToken cancellationToken = default);
    void Play();
    void Pause();
    void Stop();
    void Seek(TimeSpan position);
}

public interface IGallerySaver
{
    Task<string> SavePngToGalleryAsync(byte[] pngBytes, string fileName, CancellationToken cancellationToken = default);
}

public interface IAudioRecorder : IDisposable
{
    bool IsRecording { get; }
    TimeSpan Elapsed { get; }

    event EventHandler<TimeSpan>? ElapsedChanged;
    event EventHandler<string>? MaxDurationReached;

    Task StartRecordingAsync(CancellationToken cancellationToken = default);
    Task<string?> StopRecordingAsync(CancellationToken cancellationToken = default);
    void CancelRecording();
}

public interface IUserNotifier
{
    void ShowNotification(string message);
}

public interface INeuralAudioEnhancer : IDisposable
{
    bool IsNeuralModelReady { get; }
    Task<byte[]> EnhanceWavAsync(byte[] wavBytes, CancellationToken cancellationToken = default);
}

public interface INeuralAudioCodec : IDisposable
{
    bool IsReady { get; }
    bool IsDownloading { get; }
    string StatusLabel { get; }

    Task<bool> EnsureModelsReadyAsync(IProgress<string>? progress = null, CancellationToken cancellationToken = default);
    Task<byte[]?> EncodeToSnacBytesAsync(float[] pcmMono, int sampleRate, int durationMs, CancellationToken cancellationToken = default);
    Task<(byte[]? WavBytes, int DurationMs)> DecodeSnacBytesToWavAsync(byte[] snacBytes, CancellationToken cancellationToken = default);
}

public sealed record VaultSaveResult(
    string QrText,
    string IdHex,
    bool UploadedToCloud,
    string StatusNote);

public sealed record VaultFetchResult(
    bool Success,
    AudioFormat Format,
    int DurationMs,
    byte[]? AudioBytes,
    bool FromOfflineCache,
    string? ErrorMessage = null);

public sealed record AppUpdateInfo(
    bool HasUpdate,
    string CurrentVersion,
    string LatestVersion,
    string? DownloadUrl,
    string? ReleaseNotes);

public sealed record AppUpdateProgress(
    int Percentage,
    long BytesDownloaded,
    long TotalBytes,
    string StatusText);

public interface IAppUpdateService
{
    Task<AppUpdateInfo> CheckForUpdateAsync(CancellationToken cancellationToken = default);
    Task<bool> DownloadAndInstallAsync(
        string downloadUrl,
        IProgress<AppUpdateProgress>? progress = null,
        CancellationToken cancellationToken = default);
    bool TryLaunchDownloadedInstaller();
}

public interface IAudioVaultService
{
    string ProjectUrl { get; }
    string AnonKey { get; }
    bool IsCloudConfigured { get; }
    void SetCloudCredentials(string projectUrl, string anonKey);

    Task<VaultSaveResult> SaveAndUploadEncryptedAsync(
        byte[] audioBytes,
        AudioFormat format,
        int durationMs,
        CancellationToken cancellationToken = default);

    Task<bool> CommitEncryptedBlobAsync(
        string idHex,
        byte[] encryptedBlob,
        CancellationToken cancellationToken = default);

    Task<VaultFetchResult> ResolveQrAsync(
        string qrText,
        CancellationToken cancellationToken = default);
}
