using Android.Media;
using Android.OS;
using SonoCode.Core.Interfaces;
using SonoCode.Core.Models;
using System.Diagnostics;
using System.Timers;

namespace SonoCode.Platforms.Android.Services;

public sealed class AndroidAudioRecorder : IAudioRecorder
{
    private MediaRecorder? _recorder;
    private readonly System.Timers.Timer _timer;
    private readonly Stopwatch _stopwatch = new();
    private string? _outputFilePath;
    private bool _isStopping;
    private bool _disposed;

    public bool IsRecording { get; private set; }
    public TimeSpan Elapsed => _stopwatch.Elapsed;

    public event EventHandler<TimeSpan>? ElapsedChanged;
    public event EventHandler<string>? MaxDurationReached;

    public AndroidAudioRecorder()
    {
        _timer = new System.Timers.Timer(200);
        _timer.Elapsed += OnTimerElapsed;
    }

    public Task StartRecordingAsync(CancellationToken cancellationToken = default)
    {
        if (IsRecording)
            return Task.CompletedTask;

        CleanupRecorder(deleteFile: true);

        var filePath = Path.Combine(FileSystem.CacheDirectory, $"sonocode_rec_{Guid.NewGuid():N}.m4a");
        _outputFilePath = filePath;

        MediaRecorder recorder;
        if (Build.VERSION.SdkInt >= BuildVersionCodes.S)
        {
#pragma warning disable CA1416
            recorder = new MediaRecorder(global::Android.App.Application.Context);
#pragma warning restore CA1416
        }
        else
        {
#pragma warning disable CA1422
            recorder = new MediaRecorder();
#pragma warning restore CA1422
        }

        try
        {
            recorder.SetAudioSource(AudioSource.Mic);
            recorder.SetOutputFormat(OutputFormat.Mpeg4);
            recorder.SetAudioEncoder(AudioEncoder.Aac);
            recorder.SetAudioChannels(1);
            recorder.SetAudioSamplingRate(22050);
            recorder.SetAudioEncodingBitRate(32000);
            recorder.SetMaxDuration(SonoCodeConstants.MaxDurationMs);
            recorder.SetOutputFile(filePath);
            recorder.Prepare();
            recorder.Start();

            _recorder = recorder;
            IsRecording = true;
            _isStopping = false;
            _stopwatch.Restart();
            _timer.Start();
            ElapsedChanged?.Invoke(this, TimeSpan.Zero);
        }
        catch
        {
            recorder.Release();
            recorder.Dispose();
            CleanupRecorder(deleteFile: true);
            throw;
        }

        return Task.CompletedTask;
    }

    public Task<string?> StopRecordingAsync(CancellationToken cancellationToken = default)
    {
        var path = StopInternal(deleteFile: false);
        return Task.FromResult(path);
    }

    public void CancelRecording()
    {
        StopInternal(deleteFile: true);
    }

    private void OnTimerElapsed(object? sender, ElapsedEventArgs e)
    {
        if (!IsRecording || _isStopping)
            return;

        var elapsed = _stopwatch.Elapsed;
        ElapsedChanged?.Invoke(this, elapsed);

        if (elapsed.TotalMilliseconds >= SonoCodeConstants.MaxDurationMs - 250)
        {
            var path = StopInternal(deleteFile: false);
            if (!string.IsNullOrEmpty(path))
            {
                MaxDurationReached?.Invoke(this, path);
            }
        }
    }

    private string? StopInternal(bool deleteFile)
    {
        if (!IsRecording || _isStopping)
            return null;

        _isStopping = true;
        _timer.Stop();
        _stopwatch.Stop();
        IsRecording = false;

        var savedPath = _outputFilePath;

        if (_recorder is not null)
        {
            try
            {
                _recorder.Stop();
            }
            catch
            {
                // MediaRecorder.Stop() throws if recording was < ~0.5s
                deleteFile = true;
            }
            finally
            {
                try { _recorder.Reset(); } catch { }
                try { _recorder.Release(); } catch { }
                _recorder.Dispose();
                _recorder = null;
            }
        }

        if (deleteFile)
        {
            if (!string.IsNullOrEmpty(savedPath) && File.Exists(savedPath))
                try { File.Delete(savedPath); } catch { }
            _outputFilePath = null;
            _isStopping = false;
            return null;
        }

        _outputFilePath = null;
        _isStopping = false;
        return !string.IsNullOrEmpty(savedPath) && File.Exists(savedPath) ? savedPath : null;
    }

    private void CleanupRecorder(bool deleteFile)
    {
        _timer.Stop();
        _stopwatch.Reset();
        IsRecording = false;

        if (_recorder is not null)
        {
            try { _recorder.Release(); } catch { }
            _recorder.Dispose();
            _recorder = null;
        }

        if (deleteFile && !string.IsNullOrEmpty(_outputFilePath) && File.Exists(_outputFilePath))
        {
            try { File.Delete(_outputFilePath); } catch { }
            _outputFilePath = null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CleanupRecorder(deleteFile: true);
        _timer.Dispose();
    }
}
