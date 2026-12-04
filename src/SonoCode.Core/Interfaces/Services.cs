using SonoCode.Core.Models;

namespace SonoCode.Core.Interfaces;

public interface IAudioProcessor
{
    Task<ProcessedAudio> ProcessAudioFileAsync(string filePath, string? displayName = null, CancellationToken cancellationToken = default);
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
    void Play();
    void Pause();
    void Stop();
    void Seek(TimeSpan position);
}

public interface IGallerySaver
{
    Task<string> SavePngToGalleryAsync(byte[] pngBytes, string fileName, CancellationToken cancellationToken = default);
}
