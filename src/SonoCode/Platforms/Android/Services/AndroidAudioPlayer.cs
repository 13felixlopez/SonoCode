using Android.Media;
using SonoCode.Core.Interfaces;
using SonoCode.Core.Models;
using System.Timers;
using CoreAudioFormat = SonoCode.Core.Models.AudioFormat;

namespace SonoCode.Platforms.Android.Services;

public sealed class AndroidAudioPlayer : IAudioPlayer
{
    private static readonly object ActivePlayersLock = new();
    private static readonly List<WeakReference<AndroidAudioPlayer>> ActivePlayers = [];

    private MediaPlayer? _player;
    private readonly System.Timers.Timer _timer;
    private string? _tempFilePath;
    private bool _disposed;

    public static void PauseAllActive()
    {
        List<AndroidAudioPlayer> toPause = [];
        lock (ActivePlayersLock)
        {
            for (int i = ActivePlayers.Count - 1; i >= 0; i--)
            {
                if (ActivePlayers[i].TryGetTarget(out var target) && !target._disposed)
                {
                    toPause.Add(target);
                }
                else
                {
                    ActivePlayers.RemoveAt(i);
                }
            }
        }

        foreach (var player in toPause)
        {
            try
            {
                if (player.IsPlaying)
                    player.Pause();
            }
            catch
            {
                // Ignore transient MediaPlayer state errors during backgrounding
            }
        }
    }

    public bool IsPlaying => _player?.IsPlaying ?? false;
    public TimeSpan Duration => _player is not null ? TimeSpan.FromMilliseconds(Math.Max(0, _player.Duration)) : TimeSpan.Zero;
    public TimeSpan Position => _player is not null ? TimeSpan.FromMilliseconds(Math.Max(0, _player.CurrentPosition)) : TimeSpan.Zero;

    public event EventHandler<TimeSpan>? PositionChanged;
    public event EventHandler? PlaybackCompleted;
    public event EventHandler<bool>? PlayingStateChanged;

    public AndroidAudioPlayer()
    {
        _timer = new System.Timers.Timer(150);
        _timer.Elapsed += OnTimerElapsed;
        lock (ActivePlayersLock)
        {
            ActivePlayers.Add(new WeakReference<AndroidAudioPlayer>(this));
        }
    }

    public async Task LoadAsync(byte[] audioBytes, CoreAudioFormat format, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(audioBytes);
        ReleasePlayer();

        var ext = format == CoreAudioFormat.Unknown ? ".m4a" : format.ToFileExtension();
        var filePath = Path.Combine(FileSystem.CacheDirectory, $"sonocode_play_{Guid.NewGuid():N}{ext}");
        await File.WriteAllBytesAsync(filePath, audioBytes, cancellationToken);
        _tempFilePath = filePath;

        PreparePlayerForFile(filePath);
    }

    public Task LoadFileAsync(string filePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            throw new FileNotFoundException("Archivo de audio no encontrado.", filePath);

        ReleasePlayer();
        // Do not assign _tempFilePath so caller-owned file is not deleted
        PreparePlayerForFile(filePath);
        return Task.CompletedTask;
    }

    private void PreparePlayerForFile(string filePath)
    {
        var player = new MediaPlayer();
        player.SetDataSource(filePath);
        player.Prepare();
        player.Completion += (_, _) =>
        {
            _timer.Stop();
            PlayingStateChanged?.Invoke(this, false);
            PositionChanged?.Invoke(this, Duration);
            PlaybackCompleted?.Invoke(this, EventArgs.Empty);
        };

        _player = player;
        PositionChanged?.Invoke(this, TimeSpan.Zero);
        PlayingStateChanged?.Invoke(this, false);
    }

    public void Play()
    {
        if (_player is null) return;
        _player.Start();
        _timer.Start();
        PlayingStateChanged?.Invoke(this, true);
    }

    public void Pause()
    {
        if (_player is null) return;
        if (_player.IsPlaying)
            _player.Pause();
        _timer.Stop();
        PlayingStateChanged?.Invoke(this, false);
    }

    public void Stop()
    {
        if (_player is null) return;
        _timer.Stop();
        if (_player.IsPlaying)
            _player.Pause();
        _player.SeekTo(0);
        PlayingStateChanged?.Invoke(this, false);
        PositionChanged?.Invoke(this, TimeSpan.Zero);
    }

    public void Seek(TimeSpan position)
    {
        if (_player is null) return;
        int ms = (int)Math.Clamp(position.TotalMilliseconds, 0, Math.Max(0, _player.Duration));
        _player.SeekTo(ms);
        PositionChanged?.Invoke(this, TimeSpan.FromMilliseconds(ms));
    }

    private void OnTimerElapsed(object? sender, ElapsedEventArgs e)
    {
        if (_player is null) return;
        try
        {
            if (_player.IsPlaying)
            {
                PositionChanged?.Invoke(this, Position);
            }
        }
        catch
        {
            // Ignore transient MediaPlayer state races
        }
    }

    private void ReleasePlayer()
    {
        _timer.Stop();
        if (_player is not null)
        {
            try
            {
                if (_player.IsPlaying)
                    _player.Stop();
                _player.Release();
                _player.Dispose();
            }
            catch
            {
                // Ignore cleanup exceptions
            }
            _player = null;
        }

        if (!string.IsNullOrEmpty(_tempFilePath) && File.Exists(_tempFilePath))
        {
            try { File.Delete(_tempFilePath); } catch { }
            _tempFilePath = null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (ActivePlayersLock)
        {
            ActivePlayers.RemoveAll(wr => !wr.TryGetTarget(out var target) || ReferenceEquals(target, this));
        }
        ReleasePlayer();
        _timer.Dispose();
    }
}
