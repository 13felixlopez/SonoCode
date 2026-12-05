using SonoCode.Core.Interfaces;

namespace SonoCode.Views;

public partial class UpdateDownloadPage : ContentPage
{
    private readonly IAppUpdateService _updater;
    private readonly AppUpdateInfo _info;
    private CancellationTokenSource? _cts;
    private bool _isDownloading;
    private bool _downloadCompleted;
    private bool _startedOnce;

    public UpdateDownloadPage(IAppUpdateService updater, AppUpdateInfo info)
    {
        InitializeComponent();
        _updater = updater;
        _info = info;

        VersionBadgeLabel.Text = $"v{info.CurrentVersion} → v{info.LatestVersion}";

        if (!string.IsNullOrWhiteSpace(info.ReleaseNotes))
        {
            NotesLabel.Text = info.ReleaseNotes.Trim();
            NotesCard.IsVisible = true;
        }
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (!_startedOnce)
        {
            _startedOnce = true;
            _ = StartDownloadAsync();
        }
    }

    protected override bool OnBackButtonPressed()
    {
        if (_isDownloading)
        {
            _cts?.Cancel();
            return true;
        }
        return base.OnBackButtonPressed();
    }

    private async Task StartDownloadAsync()
    {
        if (_isDownloading || string.IsNullOrWhiteSpace(_info.DownloadUrl))
            return;

        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        _isDownloading = true;

        SetDownloadingState();

        var progress = new Progress<AppUpdateProgress>(p =>
        {
            MainThread.BeginInvokeOnMainThread(() => ApplyProgress(p));
        });

        try
        {
            bool ok = await _updater.DownloadAndInstallAsync(_info.DownloadUrl, progress, _cts.Token);
            _isDownloading = false;

            if (ok)
            {
                SetCompletedState();
            }
            else
            {
                SetErrorState("No se pudo completar la descarga. Verifica tu conexión a internet e intenta de nuevo.");
            }
        }
        catch (OperationCanceledException)
        {
            _isDownloading = false;
            SetCancelledState();
        }
        catch
        {
            _isDownloading = false;
            SetErrorState("Ocurrió un error inesperado al descargar la actualización.");
        }
    }

    private void ApplyProgress(AppUpdateProgress p)
    {
        PercentLabel.Text = $"{p.Percentage}%";
        DownloadProgressBar.Progress = Math.Clamp(p.Percentage / 100.0, 0.0, 1.0);
        StatusLabel.Text = p.StatusText;

        if (p.TotalBytes > 0)
        {
            BytesLabel.Text = $"{FormatMb(p.BytesDownloaded)} / {FormatMb(p.TotalBytes)}";
        }
        else if (p.BytesDownloaded > 0)
        {
            BytesLabel.Text = FormatMb(p.BytesDownloaded);
        }
        else
        {
            BytesLabel.Text = "Preparando...";
        }
    }

    private void SetDownloadingState()
    {
        _downloadCompleted = false;
        PercentLabel.Text = "0%";
        PercentLabel.TextColor = (Color)Application.Current!.Resources["AccentCyan"];
        DownloadProgressBar.Progress = 0;
        DownloadProgressBar.ProgressColor = (Color)Application.Current!.Resources["AccentCyan"];
        BytesLabel.Text = "Preparando...";
        StatusLabel.Text = "Conectando con el servidor de descargas...";
        HintLabel.Text = "No cierres la aplicación mientras se descarga el paquete de instalación.";
        BusySpinner.IsVisible = true;
        BusySpinner.IsRunning = true;

        PrimaryActionButton.IsVisible = false;
        SecondaryActionButton.Text = "Cancelar descarga";
        SecondaryActionButton.IsEnabled = true;
    }

    private void SetCompletedState()
    {
        _downloadCompleted = true;
        PercentLabel.Text = "100%";
        PercentLabel.TextColor = (Color)Application.Current!.Resources["SuccessGreen"];
        DownloadProgressBar.Progress = 1.0;
        DownloadProgressBar.ProgressColor = (Color)Application.Current!.Resources["SuccessGreen"];
        StatusLabel.Text = "Descarga completada. Se abrió el instalador de Android.";
        HintLabel.Text = "Si Android te pidió habilitar \"Instalar aplicaciones desconocidas\", regresa aquí y pulsa \"Abrir instalador de nuevo\".";
        BusySpinner.IsRunning = false;
        BusySpinner.IsVisible = false;

        PrimaryActionButton.Text = "Abrir instalador de nuevo";
        PrimaryActionButton.IsVisible = true;
        SecondaryActionButton.Text = "Cerrar";
    }

    private void SetCancelledState()
    {
        PercentLabel.TextColor = (Color)Application.Current!.Resources["TextSecondary"];
        StatusLabel.Text = "Descarga cancelada por el usuario.";
        HintLabel.Text = "Puedes reintentar cuando gustes o cerrar esta pantalla.";
        BusySpinner.IsRunning = false;
        BusySpinner.IsVisible = false;

        PrimaryActionButton.Text = "Reintentar descarga";
        PrimaryActionButton.IsVisible = true;
        SecondaryActionButton.Text = "Cerrar";
    }

    private void SetErrorState(string message)
    {
        PercentLabel.TextColor = (Color)Application.Current!.Resources["DangerRed"];
        DownloadProgressBar.ProgressColor = (Color)Application.Current!.Resources["DangerRed"];
        StatusLabel.Text = message;
        HintLabel.Text = "Asegúrate de tener conexión estable y espacio libre en tu dispositivo.";
        BusySpinner.IsRunning = false;
        BusySpinner.IsVisible = false;

        PrimaryActionButton.Text = "Reintentar descarga";
        PrimaryActionButton.IsVisible = true;
        SecondaryActionButton.Text = "Cerrar";
    }

    private void OnPrimaryActionClicked(object? sender, EventArgs e)
    {
        if (_downloadCompleted && _updater.TryLaunchDownloadedInstaller())
            return;

        _ = StartDownloadAsync();
    }

    private async void OnSecondaryActionClicked(object? sender, EventArgs e)
    {
        if (_isDownloading)
        {
            SecondaryActionButton.IsEnabled = false;
            StatusLabel.Text = "Cancelando descarga...";
            _cts?.Cancel();
            return;
        }

        _cts?.Dispose();
        await Navigation.PopModalAsync();
    }

    private static string FormatMb(long bytes)
    {
        double mb = bytes / (1024.0 * 1024.0);
        return $"{mb:0.0} MB";
    }
}
