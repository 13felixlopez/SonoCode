using SonoCode.Core.Interfaces;

namespace SonoCode;

public partial class AppShell : Shell
{
    private bool _checkedUpdatesOnLaunch;

    public AppShell()
    {
        InitializeComponent();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (!_checkedUpdatesOnLaunch)
        {
            _checkedUpdatesOnLaunch = true;
            _ = CheckForUpdatesAsync(silentIfUpToDate: true);
        }
    }

    public async Task CheckForUpdatesAsync(bool silentIfUpToDate)
    {
        try
        {
            var updater = Handler?.MauiContext?.Services.GetService<IAppUpdateService>();
            if (updater is null) return;

            var info = await updater.CheckForUpdateAsync();
            if (!info.HasUpdate || string.IsNullOrWhiteSpace(info.DownloadUrl))
            {
                if (!silentIfUpToDate)
                {
                    await DisplayAlert("SonoCode", $"Ya tienes la última versión instalada (v{info.CurrentVersion}).", "Aceptar");
                }
                return;
            }

            var notes = string.IsNullOrWhiteSpace(info.ReleaseNotes)
                ? $"Hay una nueva versión disponible (v{info.LatestVersion}). ¿Deseas descargarla e instalarla ahora?"
                : $"Nueva versión v{info.LatestVersion} disponible:\n\n{info.ReleaseNotes.Trim()}\n\n¿Deseas descargarla e instalarla ahora?";

            bool confirm = await DisplayAlert("Actualización disponible", notes, "Actualizar", "Después");
            if (!confirm) return;

            var notifier = Handler?.MauiContext?.Services.GetService<IUserNotifier>();
            notifier?.ShowNotification($"Descargando SonoCode v{info.LatestVersion}...");

            bool ok = await updater.DownloadAndInstallAsync(info.DownloadUrl);
            if (!ok)
            {
                await DisplayAlert("Error de actualización", "No se pudo descargar la actualización. Intenta nuevamente más tarde.", "Aceptar");
            }
        }
        catch
        {
            if (!silentIfUpToDate)
            {
                await DisplayAlert("Actualizaciones", "No se pudo comprobar si hay actualizaciones. Verifica tu conexión.", "Aceptar");
            }
        }
    }
}
