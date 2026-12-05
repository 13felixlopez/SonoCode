using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SonoCode.Core;
using SonoCode.Core.Audio;
using SonoCode.Core.Interfaces;
using SonoCode.Core.Models;

namespace SonoCode.ViewModels;

public partial class CreateViewModel : ObservableObject, IDisposable
{
    private readonly IAudioProcessor _audioProcessor;
    private readonly IAudioPlayer _audioPlayer;
    private readonly IAudioRecorder _audioRecorder;
    private readonly IGallerySaver _gallerySaver;
    private readonly IUserNotifier _userNotifier;
    private readonly INeuralAudioCodec _neuralCodec;
    private readonly IAudioVaultService _audioVault;
    private readonly SonoCodeEngine _engine;

    private ProcessedAudio? _currentAudio;
    private byte[]? _currentCardPng;
    private byte[]? _cachedLogoBytes;
    private string? _cachedCloudQrText;
    private string? _pendingVaultIdHex;
    private byte[]? _pendingEncryptedBlob;
    private bool _isCurrentCloudSynced;

    // Pending file for trimming (> 60s)
    private string? _pendingTrimFilePath;
    private string? _pendingTrimFileName;

    [ObservableProperty] private string _cardTitle = string.Empty;
    [ObservableProperty] private CardTheme _selectedTheme = CardTheme.TattooStencil;
    [ObservableProperty] private CodeVisualStyle _selectedVisualStyle = CodeVisualStyle.CloudTattooQr;
    [ObservableProperty] private ImageSource? _cardPreview;
    [ObservableProperty] private bool _hasCard;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isRecording;
    [ObservableProperty] private bool _isFirebaseConfigured;
    [ObservableProperty] private string _firebaseStatusText = string.Empty;
    [ObservableProperty] private bool _isNeuralAiReady;
    [ObservableProperty] private string _neuralAiStatusText = string.Empty;
    [ObservableProperty] private string _recordingElapsedLabel = "00:00 / 01:00";
    [ObservableProperty] private double _recordingProgress;

    // Trim state (> 60s audio)
    [ObservableProperty] private bool _isTrimming;
    [ObservableProperty] private double _trimTotalSeconds = 120;
    [ObservableProperty] private double _trimMaxStartSeconds = 115;
    [ObservableProperty] private double _trimStartSeconds;
    [ObservableProperty] private double _trimMaxDurationSeconds = 60;
    [ObservableProperty] private double _trimDurationSeconds = 60;
    [ObservableProperty] private string _trimSummaryLabel = string.Empty;
    [ObservableProperty] private string _trimStartLabel = "00:00";
    [ObservableProperty] private string _trimDurationLabel = "60 s";

    [ObservableProperty] private string _statusMessage = "Sube un audio o graba hasta 60 segundos para crear tu código sonoro.";
    [ObservableProperty] private bool _isError;
    [ObservableProperty] private bool _isPlaying;
    [ObservableProperty] private string _durationLabel = "00:00";
    [ObservableProperty] private string _positionLabel = "00:00";
    [ObservableProperty] private double _playbackProgress;
    [ObservableProperty] private string _cardSizeInfo = string.Empty;

    public bool ShowEmptyState => !HasCard && !IsTrimming && !IsRecording;

    public CreateViewModel(
        IAudioProcessor audioProcessor,
        IAudioPlayer audioPlayer,
        IAudioRecorder audioRecorder,
        IGallerySaver gallerySaver,
        IUserNotifier userNotifier,
        INeuralAudioCodec neuralCodec,
        IAudioVaultService audioVault,
        SonoCodeEngine engine)
    {
        _audioProcessor = audioProcessor;
        _audioPlayer = audioPlayer;
        _audioRecorder = audioRecorder;
        _gallerySaver = gallerySaver;
        _userNotifier = userNotifier;
        _neuralCodec = neuralCodec;
        _audioVault = audioVault;
        _engine = engine;

        IsNeuralAiReady = _neuralCodec.IsReady;
        NeuralAiStatusText = _neuralCodec.StatusLabel;
        RefreshFirebaseStatus();

        _audioPlayer.PlayingStateChanged += (_, playing) =>
            MainThread.BeginInvokeOnMainThread(() => IsPlaying = playing);

        _audioPlayer.PositionChanged += (_, pos) =>
            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (IsTrimming)
                {
                    double endSec = TrimStartSeconds + TrimDurationSeconds;
                    if (pos.TotalSeconds >= endSec)
                    {
                        _audioPlayer.Pause();
                    }
                    return;
                }

                PositionLabel = FormatTime(pos);
                var dur = _audioPlayer.Duration.TotalMilliseconds;
                PlaybackProgress = dur > 0 ? Math.Clamp(pos.TotalMilliseconds / dur, 0, 1) : 0;
            });

        _audioRecorder.ElapsedChanged += (_, elapsed) =>
            MainThread.BeginInvokeOnMainThread(() =>
            {
                var clamped = elapsed.TotalMilliseconds > SonoCodeConstants.MaxDurationMs
                    ? TimeSpan.FromMilliseconds(SonoCodeConstants.MaxDurationMs)
                    : elapsed;
                RecordingElapsedLabel = $"{FormatTime(clamped)} / 01:00";
                RecordingProgress = Math.Clamp(clamped.TotalMilliseconds / SonoCodeConstants.MaxDurationMs, 0, 1);
            });

        _audioRecorder.MaxDurationReached += (_, recordedPath) =>
            MainThread.BeginInvokeOnMainThread(async () =>
            {
                IsRecording = false;
                await ProcessRecordedFileAsync(recordedPath);
            });
    }

    partial void OnHasCardChanged(bool value) => OnPropertyChanged(nameof(ShowEmptyState));
    partial void OnIsTrimmingChanged(bool value) => OnPropertyChanged(nameof(ShowEmptyState));
    partial void OnIsRecordingChanged(bool value) => OnPropertyChanged(nameof(ShowEmptyState));

    partial void OnSelectedThemeChanged(CardTheme value)
    {
        if (_currentAudio is not null)
            _ = RegenerateCardAsync();
    }

    partial void OnSelectedVisualStyleChanged(CodeVisualStyle value)
    {
        if (_currentAudio is not null)
            _ = RegenerateCardAsync();
    }

    partial void OnTrimStartSecondsChanged(double value)
    {
        double remaining = Math.Max(2, TrimTotalSeconds - value);
        TrimMaxDurationSeconds = Math.Min(SonoCodeConstants.MaxDurationSeconds, remaining);
        if (TrimDurationSeconds > TrimMaxDurationSeconds)
            TrimDurationSeconds = TrimMaxDurationSeconds;
        UpdateTrimLabels();
    }

    partial void OnTrimDurationSecondsChanged(double value)
    {
        UpdateTrimLabels();
    }

    private void UpdateTrimLabels()
    {
        var startTs = TimeSpan.FromSeconds(Math.Max(0, TrimStartSeconds));
        var endTs = TimeSpan.FromSeconds(Math.Min(TrimTotalSeconds, TrimStartSeconds + TrimDurationSeconds));
        var totalTs = TimeSpan.FromSeconds(TrimTotalSeconds);
        TrimStartLabel = FormatTime(startTs);
        TrimDurationLabel = $"{(int)Math.Round(TrimDurationSeconds)} s";
        TrimSummaryLabel = $"Fragmento: {FormatTime(startTs)} → {FormatTime(endTs)} ({(int)Math.Round(TrimDurationSeconds)} s de {FormatTime(totalTs)})";
    }

    [RelayCommand]
    private async Task PickAudioAsync()
    {
        if (IsBusy || IsRecording) return;

        try
        {
            var audioFileType = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
            {
                { DevicePlatform.Android, ["audio/*", "audio/mpeg", "audio/mp4", "audio/x-m4a", "audio/wav", "audio/ogg", "audio/aac"] }
            });

            var result = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = "Selecciona un audio (si dura más de 60 s podrás recortarlo)",
                FileTypes = audioFileType
            });

            if (result is null)
                return;

            IsBusy = true;
            IsError = false;
            CleanupPendingTrimFile();
            IsTrimming = false;
            _audioPlayer.Stop();
            StatusMessage = "Leyendo archivo de audio...";

            var ext = Path.GetExtension(result.FileName);
            if (string.IsNullOrWhiteSpace(ext)) ext = ".m4a";
            var tempInput = Path.Combine(FileSystem.CacheDirectory, $"sonocode_in_{Guid.NewGuid():N}{ext}");

            await using (var src = await result.OpenReadAsync())
            await using (var dst = File.Create(tempInput))
            {
                await src.CopyToAsync(dst);
            }

            int durationMs = await _audioProcessor.GetAudioDurationMsAsync(tempInput);
            if (durationMs <= 0)
            {
                try { File.Delete(tempInput); } catch { }
                throw new InvalidDataException("No se pudo leer la duración del audio. Verifica que el archivo sea válido.");
            }

            if (durationMs > SonoCodeConstants.MaxDurationMs)
            {
                // Enter interactive Trim mode instead of rejecting!
                _pendingTrimFilePath = tempInput;
                _pendingTrimFileName = result.FileName;
                TrimTotalSeconds = durationMs / 1000.0;
                TrimMaxStartSeconds = Math.Max(1, TrimTotalSeconds - 2);
                TrimStartSeconds = 0;
                TrimMaxDurationSeconds = SonoCodeConstants.MaxDurationSeconds;
                TrimDurationSeconds = SonoCodeConstants.MaxDurationSeconds;
                UpdateTrimLabels();

                await _audioPlayer.LoadFileAsync(tempInput);
                HasCard = false;
                IsTrimming = true;
                StatusMessage = $"Este audio dura {FormatTime(TimeSpan.FromMilliseconds(durationMs))}. Elige qué fragmento de hasta 60 s quieres usar.";
                return;
            }

            try
            {
                StatusMessage = "Analizando audio y generando Tarjeta Sonora...";
                await ProcessAudioPathInternalAsync(tempInput, result.FileName);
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
    private void PreviewTrimSegment()
    {
        if (!IsTrimming) return;

        if (_audioPlayer.IsPlaying)
        {
            _audioPlayer.Pause();
        }
        else
        {
            _audioPlayer.Seek(TimeSpan.FromSeconds(TrimStartSeconds));
            _audioPlayer.Play();
        }
    }

    [RelayCommand]
    private async Task ConfirmTrimAsync()
    {
        if (!IsTrimming || string.IsNullOrEmpty(_pendingTrimFilePath) || IsBusy)
            return;

        try
        {
            IsBusy = true;
            IsError = false;
            _audioPlayer.Stop();
            StatusMessage = "Recortando fragmento y generando Tarjeta Sonora...";

            int startMs = (int)Math.Round(TrimStartSeconds * 1000.0);
            int endMs = (int)Math.Round((TrimStartSeconds + TrimDurationSeconds) * 1000.0);
            var filePath = _pendingTrimFilePath;
            var fileName = _pendingTrimFileName ?? "Audio recortado.m4a";

            IsTrimming = false;
            await ProcessAudioPathInternalAsync(filePath, fileName, startMs, endMs);
        }
        catch (Exception ex)
        {
            IsError = true;
            StatusMessage = ex.Message;
        }
        finally
        {
            CleanupPendingTrimFile();
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void CancelTrim()
    {
        _audioPlayer.Stop();
        IsTrimming = false;
        CleanupPendingTrimFile();
        IsError = false;
        StatusMessage = "Recorte cancelado. Sube otro audio o graba uno nuevo.";
    }

    [RelayCommand]
    private async Task StartRecordingAsync()
    {
        if (IsBusy || IsRecording) return;

        try
        {
            var micStatus = await Permissions.CheckStatusAsync<Permissions.Microphone>();
            if (micStatus != PermissionStatus.Granted)
            {
                micStatus = await Permissions.RequestAsync<Permissions.Microphone>();
                if (micStatus != PermissionStatus.Granted)
                {
                    IsError = true;
                    StatusMessage = "Se necesita permiso de micrófono para grabar audio. También puedes subir un archivo.";
                    return;
                }
            }

            _audioPlayer.Stop();
            IsTrimming = false;
            CleanupPendingTrimFile();
            IsError = false;
            RecordingElapsedLabel = "00:00 / 01:00";
            RecordingProgress = 0;

            await _audioRecorder.StartRecordingAsync();
            IsRecording = true;
            StatusMessage = "Grabando audio (máximo 60 segundos)...";
        }
        catch (Exception ex)
        {
            IsRecording = false;
            IsError = true;
            StatusMessage = $"No se pudo iniciar la grabación: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task StopRecordingAsync()
    {
        if (!IsRecording) return;

        try
        {
            IsRecording = false;
            var recordedPath = await _audioRecorder.StopRecordingAsync();
            if (string.IsNullOrEmpty(recordedPath))
            {
                IsError = true;
                StatusMessage = "La grabación fue demasiado corta. Intenta grabar al menos 1 segundo.";
                return;
            }

            await ProcessRecordedFileAsync(recordedPath);
        }
        catch (Exception ex)
        {
            IsError = true;
            StatusMessage = $"Error al detener la grabación: {ex.Message}";
        }
    }

    [RelayCommand]
    private void CancelRecording()
    {
        if (!IsRecording) return;
        _audioRecorder.CancelRecording();
        IsRecording = false;
        RecordingProgress = 0;
        RecordingElapsedLabel = "00:00 / 01:00";
        IsError = false;
        StatusMessage = "Grabación cancelada.";
    }

    private async Task ProcessRecordedFileAsync(string recordedPath)
    {
        try
        {
            IsBusy = true;
            IsError = false;
            StatusMessage = "Procesando grabación y generando Tarjeta Sonora...";

            var defaultTitle = $"Grabación {DateTime.Now:HH:mm}";
            await ProcessAudioPathInternalAsync(recordedPath, $"{defaultTitle}.m4a");
        }
        catch (Exception ex)
        {
            IsError = true;
            StatusMessage = ex.Message;
        }
        finally
        {
            if (File.Exists(recordedPath))
                try { File.Delete(recordedPath); } catch { }
            IsBusy = false;
        }
    }

    private async Task ProcessAudioPathInternalAsync(
        string filePath,
        string displayName,
        int? trimStartMs = null,
        int? trimEndMs = null)
    {
        var processed = await _audioProcessor.ProcessAudioFileAsync(filePath, displayName, trimStartMs, trimEndMs);
        _currentAudio = processed;
        _cachedCloudQrText = null;
        _pendingVaultIdHex = null;
        _pendingEncryptedBlob = null;
        _isCurrentCloudSynced = false;
        CardTitle = processed.SuggestedTitle;
        DurationLabel = FormatTime(TimeSpan.FromMilliseconds(processed.DurationMs));
        PositionLabel = "00:00";
        PlaybackProgress = 0;

        await _audioPlayer.LoadAsync(processed.CompressedAudioBytes, processed.Format);
        await RegenerateCardAsync();

        StatusMessage = "Diseño listo. Toca Guardar PNG o Compartir para activarlo y usarlo.";
    }

    [RelayCommand]
    private async Task ApplyTitleAsync()
    {
        if (_currentAudio is not null && !IsBusy)
            await RegenerateCardAsync();
    }

    [RelayCommand]
    private async Task ConfigureFirebaseAsync()
    {
        var page = Application.Current?.Windows.FirstOrDefault()?.Page;
        if (page is null) return;

        var url = await page.DisplayPromptAsync(
            "Supabase Project URL (1/2)",
            "Pega la URL de tu proyecto gratis en supabase.com (ej: https://xxxxx.supabase.co):",
            accept: "Siguiente",
            cancel: "Cancelar",
            placeholder: "https://xxxxx.supabase.co",
            initialValue: _audioVault.ProjectUrl);

        if (url is null) return;

        var key = await page.DisplayPromptAsync(
            "Supabase Anon Key (2/2)",
            "Pega tu clave pública 'anon' (Project Settings → API). Tu audio siempre se sube cifrado con AES-128:",
            accept: "Guardar",
            cancel: "Cancelar",
            placeholder: "eyJhbGci...",
            initialValue: _audioVault.AnonKey);

        if (key is null) return;

        _audioVault.SetCloudCredentials(url, key);
        RefreshFirebaseStatus();

        if (_currentAudio is not null && SelectedVisualStyle == CodeVisualStyle.CloudTattooQr)
        {
            _cachedCloudQrText = null;
            _pendingVaultIdHex = null;
            _pendingEncryptedBlob = null;
            _isCurrentCloudSynced = false;
            await RegenerateCardAsync();
        }
    }

    private void RefreshFirebaseStatus()
    {
        IsFirebaseConfigured = _audioVault.IsCloudConfigured;
        FirebaseStatusText = string.Empty;
    }

    [RelayCommand]
    private void SelectVisualStyle(string styleName)
    {
        SelectedVisualStyle = styleName switch
        {
            "CloudTattooQr" => CodeVisualStyle.CloudTattooQr,
            "HighFidelityQr" => CodeVisualStyle.HighFidelityQr,
            _ => CodeVisualStyle.TattooWave
        };
    }

    [RelayCommand]
    private void SelectTheme(string themeName)
    {
        SelectedTheme = themeName switch
        {
            "TattooStencil" => CardTheme.TattooStencil,
            "EditorialPaper" => CardTheme.EditorialPaper,
            "NeonCyan" => CardTheme.NeonCyan,
            _ => CardTheme.Midnight
        };
    }

    [RelayCommand]
    private void TogglePlay()
    {
        if (!HasCard || IsRecording || IsTrimming) return;
        if (_audioPlayer.IsPlaying)
            _audioPlayer.Pause();
        else
            _audioPlayer.Play();
    }

    [RelayCommand]
    private async Task SavePngAsync()
    {
        if (_currentCardPng is null || IsBusy || IsRecording) return;

        try
        {
            IsBusy = true;
            IsError = false;
            StatusMessage = "Activando código y guardando en galería...";

            await EnsureCurrentCloudCommittedAsync();

            var safeTitle = SanitizeFileName(string.IsNullOrWhiteSpace(CardTitle) ? "SonoCode" : CardTitle);
            var fileName = $"SonoCode_{safeTitle}_{DateTime.Now:yyyyMMdd_HHmmss}.png";
            var savedPath = await _gallerySaver.SavePngToGalleryAsync(_currentCardPng, fileName);

            StatusMessage = $"¡Diseño guardado con éxito en {savedPath}!";
            _userNotifier.ShowNotification($"Imagen guardada en {savedPath}");
        }
        catch (Exception ex)
        {
            IsError = true;
            StatusMessage = $"No se pudo guardar: {ex.Message}";
            _userNotifier.ShowNotification("Error al guardar la imagen.");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task SharePngAsync()
    {
        if (_currentCardPng is null || IsBusy || IsRecording) return;

        try
        {
            IsBusy = true;
            IsError = false;
            StatusMessage = "Preparando código para compartir...";

            await EnsureCurrentCloudCommittedAsync();

            var safeTitle = SanitizeFileName(string.IsNullOrWhiteSpace(CardTitle) ? "SonoCode" : CardTitle);
            var sharePath = Path.Combine(FileSystem.CacheDirectory, $"SonoCode_{safeTitle}.png");
            await File.WriteAllBytesAsync(sharePath, _currentCardPng);

            await Share.Default.RequestAsync(new ShareFileRequest
            {
                Title = "Compartir SonoCode",
                File = new ShareFile(sharePath, "image/png")
            });

            StatusMessage = "Código listo y compartido.";
        }
        catch (Exception ex)
        {
            IsError = true;
            StatusMessage = $"No se pudo compartir: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task EnsureCurrentCloudCommittedAsync()
    {
        if (SelectedVisualStyle != CodeVisualStyle.CloudTattooQr
            || _isCurrentCloudSynced
            || string.IsNullOrWhiteSpace(_pendingVaultIdHex)
            || _pendingEncryptedBlob is null)
        {
            return;
        }

        await _audioVault.CommitEncryptedBlobAsync(_pendingVaultIdHex, _pendingEncryptedBlob);
        _isCurrentCloudSynced = true;
    }

    [RelayCommand]
    private async Task ActivateNeuralAiAsync()
    {
        if (IsBusy || _neuralCodec.IsDownloading) return;

        try
        {
            IsBusy = true;
            IsError = false;
            var progress = new Progress<string>(msg =>
            {
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    StatusMessage = msg;
                    NeuralAiStatusText = msg;
                });
            });

            bool ok = await _neuralCodec.EnsureModelsReadyAsync(progress);
            IsNeuralAiReady = _neuralCodec.IsReady;
            NeuralAiStatusText = _neuralCodec.StatusLabel;

            if (ok && _currentAudio is not null)
            {
                StatusMessage = "Regenerando QR ultra-compacto con IA SNAC 24kHz...";
                await RegenerateCardAsync();
                StatusMessage = "QR ultra-compacto generado con IA Neural SNAC 24kHz (100% offline).";
            }
        }
        catch (Exception ex)
        {
            IsError = true;
            StatusMessage = $"Error activando IA SNAC: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RegenerateCardAsync()
    {
        if (_currentAudio is null) return;

        var logo = await LoadLogoBytesAsync();
        var title = string.IsNullOrWhiteSpace(CardTitle) ? _currentAudio.SuggestedTitle : CardTitle;
        var theme = SelectedTheme;
        var visualStyle = SelectedVisualStyle;
        var audio = _currentAudio;

        string? cloudQrText = null;
        byte[]? snacPayload = null;

        if (visualStyle == CodeVisualStyle.CloudTattooQr)
        {
            // Encrypt in memory only — do NOT upload until the user taps Save or Share!
            if (string.IsNullOrWhiteSpace(_cachedCloudQrText))
            {
                _pendingEncryptedBlob = CloudVaultCrypto.EncryptAudio(
                    audio.CompressedAudioBytes,
                    audio.Format,
                    audio.DurationMs,
                    out var idHex,
                    out _,
                    out var qrText);
                _pendingVaultIdHex = idHex;
                _cachedCloudQrText = qrText;
                _isCurrentCloudSynced = false;
            }
            cloudQrText = _cachedCloudQrText;
        }
        else if (visualStyle == CodeVisualStyle.HighFidelityQr && _neuralCodec.IsReady)
        {
            try
            {
                snacPayload = await _neuralCodec.EncodeToSnacBytesAsync(audio.PcmSamplesMono, audio.PcmSampleRate, audio.DurationMs);
            }
            catch
            {
                snacPayload = null;
            }
        }

        var pngBytes = await Task.Run(() => _engine.EncodeCard(audio, title, theme, logo, snacPayload, visualStyle, cloudQrText));
        _currentCardPng = pngBytes;
        HasCard = true;
        var styleLabel = theme == CardTheme.TattooStencil ? "Stencil Tatuaje" : "Tarjeta Sonora";
        CardSizeInfo = $"{styleLabel} • {DurationLabel}";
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

    private void CleanupPendingTrimFile()
    {
        if (!string.IsNullOrEmpty(_pendingTrimFilePath) && File.Exists(_pendingTrimFilePath))
        {
            try { File.Delete(_pendingTrimFilePath); } catch { }
        }
        _pendingTrimFilePath = null;
        _pendingTrimFileName = null;
    }

    private static string FormatTime(TimeSpan ts) => $"{(int)ts.TotalMinutes:00}:{ts.Seconds:00}";

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(name.Trim().Select(c => invalid.Contains(c) || char.IsWhiteSpace(c) ? '_' : c).ToArray());
        return clean.Length > 24 ? clean[..24] : clean;
    }

    public void Dispose()
    {
        CleanupPendingTrimFile();
        _audioRecorder.Dispose();
        _audioPlayer.Dispose();
    }
}
