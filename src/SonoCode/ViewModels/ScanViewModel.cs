using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SonoCode.Core;
using SonoCode.Core.Audio;
using SonoCode.Core.Imaging;
using SonoCode.Core.Interfaces;
using SonoCode.Core.Models;

namespace SonoCode.ViewModels;

public partial class ScanViewModel : ObservableObject, IDisposable
{
    private readonly SonoCodeEngine _engine;
    private readonly IAudioPlayer _audioPlayer;
    private readonly INeuralAudioEnhancer _audioEnhancer;
    private readonly INeuralAudioCodec _neuralCodec;
    private readonly IAudioVaultService _audioVault;

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isLiveScanning;
    [ObservableProperty] private bool _hasResult;
    [ObservableProperty] private bool _isError;
    [ObservableProperty] private string _statusMessage = "Apunta la cámara al QR SonoCode para escucharlo al instante o sube un PNG.";
    [ObservableProperty] private ImageSource? _scannedImage;
    [ObservableProperty] private string _modeBadgeText = string.Empty;
    [ObservableProperty] private Color _modeBadgeColor = Color.FromArgb("#22D3EE");
    [ObservableProperty] private bool _isPlaying;
    [ObservableProperty] private string _positionLabel = "00:00";
    [ObservableProperty] private string _durationLabel = "00:00";
    [ObservableProperty] private double _playbackProgress;

    public bool ShowEmptyState => !HasResult && !IsLiveScanning;

    public ScanViewModel(
        SonoCodeEngine engine,
        IAudioPlayer audioPlayer,
        INeuralAudioEnhancer audioEnhancer,
        INeuralAudioCodec neuralCodec,
        IAudioVaultService audioVault)
    {
        _engine = engine;
        _audioPlayer = audioPlayer;
        _audioEnhancer = audioEnhancer;
        _neuralCodec = neuralCodec;
        _audioVault = audioVault;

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

    partial void OnHasResultChanged(bool value) => OnPropertyChanged(nameof(ShowEmptyState));
    partial void OnIsLiveScanningChanged(bool value) => OnPropertyChanged(nameof(ShowEmptyState));

    [RelayCommand]
    private async Task PickImageAsync()
    {
        if (IsBusy) return;

        try
        {
            var imageTypes = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
            {
                { DevicePlatform.Android, ["image/png", "image/jpeg", "image/*"] }
            });

            var result = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = "Selecciona una Tarjeta SonoCode (PNG o foto)",
                FileTypes = imageTypes
            });

            if (result is null)
                return;

            await using var stream = await result.OpenReadAsync();
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms);
            await DecodeAndLoadAsync(ms.ToArray());
        }
        catch (Exception ex)
        {
            IsError = true;
            StatusMessage = $"Error al abrir la imagen: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task ScanWithCameraAsync()
    {
        if (IsBusy) return;

        if (IsLiveScanning)
        {
            IsLiveScanning = false;
            StatusMessage = "Escáner detenido.";
            return;
        }

        try
        {
            var camStatus = await Permissions.CheckStatusAsync<Permissions.Camera>();
            if (camStatus != PermissionStatus.Granted)
            {
                camStatus = await Permissions.RequestAsync<Permissions.Camera>();
                if (camStatus != PermissionStatus.Granted)
                {
                    IsError = true;
                    StatusMessage = "Se necesita permiso de cámara para escanear en vivo. También puedes usar 'Subir PNG'.";
                    return;
                }
            }

            _audioPlayer.Stop();
            IsError = false;
            HasResult = false;
            ScannedImage = null;
            IsLiveScanning = true;
            StatusMessage = "Apunta al código QR SonoCode (lectura instantánea en vivo)...";
        }
        catch (Exception ex)
        {
            IsLiveScanning = false;
            IsError = true;
            StatusMessage = $"Error al iniciar la cámara: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task CaptureWavePhotoAsync()
    {
        if (IsBusy) return;

        try
        {
            IsLiveScanning = false;
            var camStatus = await Permissions.CheckStatusAsync<Permissions.Camera>();
            if (camStatus != PermissionStatus.Granted)
            {
                camStatus = await Permissions.RequestAsync<Permissions.Camera>();
                if (camStatus != PermissionStatus.Granted)
                {
                    IsError = true;
                    StatusMessage = "Se necesita permiso de cámara para escanear la Onda Tatuable.";
                    return;
                }
            }

            if (!MediaPicker.Default.IsCaptureSupported)
            {
                IsError = true;
                StatusMessage = "Este dispositivo no admite captura con cámara.";
                return;
            }

            var photo = await MediaPicker.Default.CapturePhotoAsync(new MediaPickerOptions
            {
                Title = "Encuadra la Onda SonoCode y sus 4 esquinas"
            });

            if (photo is null)
                return;

            await using var stream = await photo.OpenReadAsync();
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms);
            await DecodeAndLoadAsync(ms.ToArray());
        }
        catch (Exception ex)
        {
            IsError = true;
            StatusMessage = $"Error al escanear la onda: {ex.Message}";
        }
    }

    [RelayCommand]
    private void StopLiveScan()
    {
        IsLiveScanning = false;
    }

    public async Task HandleLiveQrDetectedAsync(string qrText)
    {
        if (IsBusy || !IsLiveScanning || string.IsNullOrWhiteSpace(qrText))
            return;

        var trimmed = qrText.TrimStart();
        if (!trimmed.StartsWith(CloudVaultCrypto.QrPrefix, StringComparison.Ordinal)
            && !trimmed.StartsWith(QrOpusCodec.QrPrefix, StringComparison.Ordinal)
            && !trimmed.StartsWith(QrOpusCodec.SnacQrPrefix, StringComparison.Ordinal))
            return;

        IsLiveScanning = false;
        await DecodeQrTextAndLoadAsync(trimmed);
    }

    private async Task DecodeQrTextAndLoadAsync(string qrText)
    {
        try
        {
            IsBusy = true;
            IsError = false;
            HasResult = false;
            _audioPlayer.Stop();

            // 0) Cloud Tattoo QR ("SC3:...") -> Zero-Knowledge AES-128 + Offline Cache / Firebase HD Audio!
            if (qrText.StartsWith(CloudVaultCrypto.QrPrefix, StringComparison.Ordinal))
            {
                StatusMessage = "QR Tatuaje detectado. Recuperando audio original HD...";
                var vaultRes = await _audioVault.ResolveQrAsync(qrText);
                if (!vaultRes.Success || vaultRes.AudioBytes is null)
                {
                    IsError = true;
                    StatusMessage = vaultRes.ErrorMessage ?? "No se pudo recuperar el audio HD.";
                    return;
                }

                await _audioPlayer.LoadAsync(vaultRes.AudioBytes, vaultRes.Format);
                HasResult = true;
                DurationLabel = FormatTime(_audioPlayer.Duration > TimeSpan.Zero
                    ? _audioPlayer.Duration
                    : TimeSpan.FromMilliseconds(vaultRes.DurationMs));
                PositionLabel = "00:00";
                PlaybackProgress = 0;

                ModeBadgeText = vaultRes.FromOfflineCache
                    ? "AUDIO ORIGINAL HD (CACHÉ OFFLINE)"
                    : "AUDIO ORIGINAL HD (SUPABASE → OFFLINE)";
                ModeBadgeColor = Color.FromArgb("#10B981");
                StatusMessage = vaultRes.FromOfflineCache
                    ? "Audio original HD reproducido 100% offline desde la caché del dispositivo."
                    : "Audio original HD descargado, descifrado y guardado en caché para uso offline.";
                _audioPlayer.Play();
                return;
            }

            // 1) SNAC 24kHz Neural AI QR ("SC2:...")
            if (QrOpusCodec.TryExtractSnacBytes(qrText, out var snacBytes) && snacBytes is not null)
            {
                if (!_neuralCodec.IsReady)
                {
                    StatusMessage = "Código IA SNAC detectado. Descargando decodificador 24kHz (una sola vez)...";
                    var progress = new Progress<string>(msg =>
                        MainThread.BeginInvokeOnMainThread(() => StatusMessage = msg));
                    bool ready = await _neuralCodec.EnsureModelsReadyAsync(progress);
                    if (!ready)
                    {
                        IsError = true;
                        StatusMessage = "Este código usa IA SNAC 24kHz. Conéctate a internet una vez para descargar el decodificador offline.";
                        return;
                    }
                }

                StatusMessage = "Reconstruyendo audio 24 kHz con IA Neural SNAC (100% offline)...";
                var (wavBytes, durMs) = await _neuralCodec.DecodeSnacBytesToWavAsync(snacBytes);
                if (wavBytes is null)
                {
                    IsError = true;
                    StatusMessage = "No se pudo reconstruir el audio SNAC desde este QR.";
                    return;
                }

                await _audioPlayer.LoadAsync(wavBytes, AudioFormat.Wav);
                HasResult = true;
                DurationLabel = FormatTime(_audioPlayer.Duration > TimeSpan.Zero ? _audioPlayer.Duration : TimeSpan.FromMilliseconds(durMs));
                PositionLabel = "00:00";
                PlaybackProgress = 0;
                ModeBadgeText = "IA NEURAL SNAC 24KHZ (OFFLINE)";
                ModeBadgeColor = Color.FromArgb("#10B981");
                StatusMessage = "Audio 24 kHz reconstruido por IA Neural SNAC 100% offline.";
                _audioPlayer.Play();
                return;
            }

            // 2) Opus QR ("SC1:...")
            StatusMessage = "QR detectado. Decodificando audio Opus HD...";

            var decodeResult = await Task.Run(() => _engine.DecodeQrText(qrText));
            if (!decodeResult.Success || decodeResult.AudioBytes is null)
            {
                IsError = true;
                StatusMessage = decodeResult.ErrorMessage ?? "No se pudo decodificar el audio del QR.";
                return;
            }

            var enhancedBytes = await _audioEnhancer.EnhanceWavAsync(decodeResult.AudioBytes);
            await _audioPlayer.LoadAsync(enhancedBytes, decodeResult.AudioFormat);

            HasResult = true;
            DurationLabel = FormatTime(_audioPlayer.Duration > TimeSpan.Zero
                ? _audioPlayer.Duration
                : TimeSpan.FromMilliseconds(decodeResult.DurationMs));
            PositionLabel = "00:00";
            PlaybackProgress = 0;

            ModeBadgeText = "QR OPUS HD (100% OFFLINE)";
            ModeBadgeColor = Color.FromArgb("#10B981");
            StatusMessage = "Audio Opus decodificado al instante desde la cámara 100% offline.";

            _audioPlayer.Play();
        }
        catch (Exception ex)
        {
            IsError = true;
            StatusMessage = $"No se pudo reproducir el audio: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void TogglePlay()
    {
        if (!HasResult) return;
        if (_audioPlayer.IsPlaying)
            _audioPlayer.Pause();
        else
            _audioPlayer.Play();
    }

    public void SeekToRatio(double ratio)
    {
        if (!HasResult) return;
        var dur = _audioPlayer.Duration;
        if (dur > TimeSpan.Zero)
        {
            _audioPlayer.Seek(TimeSpan.FromMilliseconds(dur.TotalMilliseconds * Math.Clamp(ratio, 0, 1)));
        }
    }

    private async Task DecodeAndLoadAsync(byte[] imageBytes)
    {
        try
        {
            IsBusy = true;
            IsError = false;
            HasResult = false;
            _audioPlayer.Stop();
            StatusMessage = "Decodificando Tarjeta SonoCode...";

            ScannedImage = ImageSource.FromStream(() => new MemoryStream(imageBytes));

            // Check if uploaded screenshot/photo contains a Cloud Tattoo QR ("SC3:...") first
            var rawQr = await Task.Run(() =>
            {
                using var bmp = ImagePreprocessor.DecodeOrientedAndScaled(imageBytes);
                return bmp is not null && QrOpusCodec.TryReadRawQrText(bmp, out var txt) ? txt : null;
            });

            if (!string.IsNullOrWhiteSpace(rawQr) && rawQr.StartsWith(CloudVaultCrypto.QrPrefix, StringComparison.Ordinal))
            {
                var vaultRes = await _audioVault.ResolveQrAsync(rawQr);
                if (vaultRes.Success && vaultRes.AudioBytes is not null)
                {
                    await _audioPlayer.LoadAsync(vaultRes.AudioBytes, vaultRes.Format);
                    HasResult = true;
                    DurationLabel = FormatTime(_audioPlayer.Duration > TimeSpan.Zero
                        ? _audioPlayer.Duration
                        : TimeSpan.FromMilliseconds(vaultRes.DurationMs));
                    PositionLabel = "00:00";
                    PlaybackProgress = 0;
                    ModeBadgeText = vaultRes.FromOfflineCache
                        ? "AUDIO ORIGINAL HD (CACHÉ OFFLINE)"
                        : "AUDIO ORIGINAL HD (FIREBASE → OFFLINE)";
                    ModeBadgeColor = Color.FromArgb("#10B981");
                    StatusMessage = "Audio original HD recuperado y descifrado del QR Tatuaje.";
                    _audioPlayer.Play();
                    return;
                }
            }

            var decodeResult = await Task.Run(() => _engine.DecodeImage(imageBytes));
            if (!decodeResult.Success || decodeResult.AudioBytes is null)
            {
                IsError = true;
                StatusMessage = decodeResult.ErrorMessage ?? "No se detectó una tarjeta SonoCode válida.";
                return;
            }

            var audioBytes = decodeResult.Mode == DecodeMode.VisualSpectralSynthesis
                ? await _audioEnhancer.EnhanceWavAsync(decodeResult.AudioBytes)
                : decodeResult.AudioBytes;

            await _audioPlayer.LoadAsync(audioBytes, decodeResult.AudioFormat);

            HasResult = true;
            DurationLabel = FormatTime(_audioPlayer.Duration > TimeSpan.Zero
                ? _audioPlayer.Duration
                : TimeSpan.FromMilliseconds(decodeResult.DurationMs));
            PositionLabel = "00:00";
            PlaybackProgress = 0;

            if (decodeResult.Mode == DecodeMode.OriginalAudioHd)
            {
                ModeBadgeText = "AUDIO ORIGINAL (HD)";
                ModeBadgeColor = Color.FromArgb("#10B981");
                StatusMessage = "Audio original recuperado sin pérdida desde el PNG.";
            }
            else
            {
                ModeBadgeText = "SONOMATRIX LPC (100% OFFLINE)";
                ModeBadgeColor = Color.FromArgb("#8B5CF6");
                StatusMessage = "Audio decodificado directamente desde el código visual 100% offline.";
            }

            _audioPlayer.Play();
        }
        catch (Exception ex)
        {
            IsError = true;
            StatusMessage = $"No se pudo reproducir el audio: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static string FormatTime(TimeSpan ts) => $"{(int)ts.TotalMinutes:00}:{ts.Seconds:00}";

    public void Dispose() => _audioPlayer.Dispose();
}
