using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SonoCode.Core;
using SonoCode.Core.Interfaces;
using SonoCode.Core.Models;

namespace SonoCode.ViewModels;

public partial class CreateViewModel : ObservableObject, IDisposable
{
    private readonly IAudioProcessor _audioProcessor;
    private readonly IAudioPlayer _audioPlayer;
    private readonly IGallerySaver _gallerySaver;
    private readonly SonoCodeEngine _engine;

    private ProcessedAudio? _currentAudio;
    private byte[]? _currentCardPng;
    private byte[]? _cachedLogoBytes;

    [ObservableProperty] private string _cardTitle = string.Empty;
    [ObservableProperty] private CardTheme _selectedTheme = CardTheme.Midnight;
    [ObservableProperty] private ImageSource? _cardPreview;
    [ObservableProperty] private bool _hasCard;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusMessage = "Sube un audio de hasta 90 segundos para generar tu Tarjeta Sonora.";
    [ObservableProperty] private bool _isError;
    [ObservableProperty] private bool _isPlaying;
    [ObservableProperty] private string _durationLabel = "00:00";
    [ObservableProperty] private string _positionLabel = "00:00";
    [ObservableProperty] private double _playbackProgress;
    [ObservableProperty] private string _cardSizeInfo = string.Empty;

    public CreateViewModel(
        IAudioProcessor audioProcessor,
        IAudioPlayer audioPlayer,
        IGallerySaver gallerySaver,
        SonoCodeEngine engine)
    {
        _audioProcessor = audioProcessor;
        _audioPlayer = audioPlayer;
        _gallerySaver = gallerySaver;
        _engine = engine;

        _audioPlayer.PlayingStateChanged += (_, playing) =>
            MainThread.BeginInvokeOnMainThread(() => IsPlaying = playing);

        _audioPlayer.PositionChanged += (_, pos) =>
            MainThread.BeginInvokeOnMainThread(() =>
            {
                PositionLabel = FormatTime(pos);
                var dur = _audioPlayer.Duration.TotalMilliseconds;
                PlaybackProgress = dur > 0 ? Math.Clamp(pos.TotalMilliseconds / dur, 0, 1) : 0;
            });
    }

    partial void OnSelectedThemeChanged(CardTheme value)
    {
        if (_currentAudio is not null)
            _ = RegenerateCardAsync();
    }

    [RelayCommand]
    private async Task PickAudioAsync()
    {
        if (IsBusy) return;

        try
        {
            var audioFileType = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
            {
                { DevicePlatform.Android, ["audio/*", "audio/mpeg", "audio/mp4", "audio/x-m4a", "audio/wav", "audio/ogg", "audio/aac"] }
            });

            var result = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = "Selecciona un audio (máx. 90 segundos)",
                FileTypes = audioFileType
            });

            if (result is null)
                return;

            IsBusy = true;
            IsError = false;
            StatusMessage = "Analizando audio y generando Tarjeta Sonora...";
            _audioPlayer.Stop();

            // Copy to local cache path so MediaExtractor can always access it
            var ext = Path.GetExtension(result.FileName);
            if (string.IsNullOrWhiteSpace(ext)) ext = ".m4a";
            var tempInput = Path.Combine(FileSystem.CacheDirectory, $"sonocode_in_{Guid.NewGuid():N}{ext}");

            try
            {
                await using (var src = await result.OpenReadAsync())
                await using (var dst = File.Create(tempInput))
                {
                    await src.CopyToAsync(dst);
                }

                var processed = await _audioProcessor.ProcessAudioFileAsync(tempInput, result.FileName);
                _currentAudio = processed;
                CardTitle = processed.SuggestedTitle;
                DurationLabel = FormatTime(TimeSpan.FromMilliseconds(processed.DurationMs));
                PositionLabel = "00:00";
                PlaybackProgress = 0;

                await _audioPlayer.LoadAsync(processed.CompressedAudioBytes, processed.Format);
                await RegenerateCardAsync();

                StatusMessage = "Tarjeta Sonora lista. Guárdala o compártela como archivo PNG.";
            }
            finally
            {
                if (File.Exists(tempInput))
                    try { File.Delete(tempInput); } catch { }
            }
        }
        catch (Exception ex)
        {
            IsError = true;
            StatusMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ApplyTitleAsync()
    {
        if (_currentAudio is not null && !IsBusy)
            await RegenerateCardAsync();
    }

    [RelayCommand]
    private void SelectTheme(string themeName)
    {
        SelectedTheme = themeName switch
        {
            "EditorialPaper" => CardTheme.EditorialPaper,
            "NeonCyan" => CardTheme.NeonCyan,
            _ => CardTheme.Midnight
        };
    }

    [RelayCommand]
    private void TogglePlay()
    {
        if (!HasCard) return;
        if (_audioPlayer.IsPlaying)
            _audioPlayer.Pause();
        else
            _audioPlayer.Play();
    }

    [RelayCommand]
    private async Task SavePngAsync()
    {
        if (_currentCardPng is null || IsBusy) return;

        try
        {
            IsBusy = true;
            IsError = false;
            var safeTitle = SanitizeFileName(string.IsNullOrWhiteSpace(CardTitle) ? "SonoCode" : CardTitle);
            var fileName = $"SonoCode_{safeTitle}_{DateTime.Now:yyyyMMdd_HHmmss}.png";
            var savedPath = await _gallerySaver.SavePngToGalleryAsync(_currentCardPng, fileName);
            StatusMessage = $"Guardado en {savedPath}";
        }
        catch (Exception ex)
        {
            IsError = true;
            StatusMessage = $"No se pudo guardar: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task SharePngAsync()
    {
        if (_currentCardPng is null || IsBusy) return;

        try
        {
            var safeTitle = SanitizeFileName(string.IsNullOrWhiteSpace(CardTitle) ? "SonoCode" : CardTitle);
            var sharePath = Path.Combine(FileSystem.CacheDirectory, $"SonoCode_{safeTitle}.png");
            await File.WriteAllBytesAsync(sharePath, _currentCardPng);

            await Share.Default.RequestAsync(new ShareFileRequest
            {
                Title = "Compartir Tarjeta SonoCode (envíala como archivo para conservar audio HD)",
                File = new ShareFile(sharePath, "image/png")
            });
        }
        catch (Exception ex)
        {
            IsError = true;
            StatusMessage = $"No se pudo compartir: {ex.Message}";
        }
    }

    private async Task RegenerateCardAsync()
    {
        if (_currentAudio is null) return;

        var logo = await LoadLogoBytesAsync();
        var title = string.IsNullOrWhiteSpace(CardTitle) ? _currentAudio.SuggestedTitle : CardTitle;
        var theme = SelectedTheme;
        var audio = _currentAudio;

        var pngBytes = await Task.Run(() => _engine.EncodeCard(audio, title, theme, logo));
        _currentCardPng = pngBytes;
        HasCard = true;
        CardSizeInfo = $"PNG HD • {pngBytes.Length / 1024.0:0.0} KB • Audio original embebido";
        CardPreview = ImageSource.FromStream(() => new MemoryStream(pngBytes));
    }

    private async Task<byte[]?> LoadLogoBytesAsync()
    {
        if (_cachedLogoBytes is not null)
            return _cachedLogoBytes;

        try
        {
            await using var stream = await FileSystem.OpenAppPackageFileAsync("sonocode_logo.png");
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms);
            _cachedLogoBytes = ms.ToArray();
            return _cachedLogoBytes;
        }
        catch
        {
            return null;
        }
    }

    private static string FormatTime(TimeSpan ts) => $"{(int)ts.TotalMinutes:00}:{ts.Seconds:00}";

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(name.Trim().Select(c => invalid.Contains(c) || char.IsWhiteSpace(c) ? '_' : c).ToArray());
        return clean.Length > 24 ? clean[..24] : clean;
    }

    public void Dispose() => _audioPlayer.Dispose();
}
