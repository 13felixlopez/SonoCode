using System.Text.Json;
using Android.Content;
using SonoCode.Core.Interfaces;
using AndroidFileProvider = AndroidX.Core.Content.FileProvider;
using JavaFile = Java.IO.File;

namespace SonoCode.Platforms.Android.Services;

/// <summary>
/// Checks GitHub Releases (13felixlopez/SonoCode) for newer APK versions,
/// downloads the release APK to cache, and launches the native Android package installer.
/// </summary>
public sealed class GitHubAppUpdateService : IAppUpdateService
{
    private const string LatestReleaseApiUrl = "https://api.github.com/repos/13felixlopez/SonoCode/releases/latest";

    private readonly HttpClient _http;

    public GitHubAppUpdateService()
    {
        _http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("SonoCode-Android-Updater/1.0");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    public async Task<AppUpdateInfo> CheckForUpdateAsync(CancellationToken cancellationToken = default)
    {
        string currentVersion = AppInfo.Current.VersionString;

        if (Connectivity.Current.NetworkAccess != NetworkAccess.Internet)
            return new AppUpdateInfo(false, currentVersion, currentVersion, null, null);

        try
        {
            using var resp = await _http.GetAsync(LatestReleaseApiUrl, cancellationToken);
            if (!resp.IsSuccessStatusCode)
                return new AppUpdateInfo(false, currentVersion, currentVersion, null, null);

            await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var root = doc.RootElement;

            string tagName = root.TryGetProperty("tag_name", out var tagEl) ? (tagEl.GetString() ?? string.Empty) : string.Empty;
            string latestClean = tagName.TrimStart('v', 'V').Trim();
            string? notes = root.TryGetProperty("body", out var bodyEl) ? bodyEl.GetString() : null;

            string? apkUrl = null;
            if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assetsEl.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var nameEl) ? nameEl.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(name) && name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
                    {
                        apkUrl = asset.TryGetProperty("browser_download_url", out var urlEl) ? urlEl.GetString() : null;
                        if (!string.IsNullOrWhiteSpace(apkUrl))
                            break;
                    }
                }
            }

            bool hasUpdate = !string.IsNullOrWhiteSpace(apkUrl)
                             && IsNewerVersion(latestClean, currentVersion);

            return new AppUpdateInfo(hasUpdate, currentVersion, string.IsNullOrWhiteSpace(latestClean) ? currentVersion : latestClean, apkUrl, notes);
        }
        catch
        {
            return new AppUpdateInfo(false, currentVersion, currentVersion, null, null);
        }
    }

    public async Task<bool> DownloadAndInstallAsync(
        string downloadUrl,
        IProgress<AppUpdateProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(downloadUrl))
            return false;

        var apkPath = Path.Combine(FileSystem.CacheDirectory, "SonoCode_update.apk");
        var tmpPath = apkPath + ".tmp";

        try
        {
            if (File.Exists(tmpPath)) File.Delete(tmpPath);

            progress?.Report(new AppUpdateProgress(0, 0, -1, "Conectando con el servidor de descargas..."));

            using var resp = await _http.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            resp.EnsureSuccessStatusCode();

            long total = resp.Content.Headers.ContentLength ?? -1;
            progress?.Report(new AppUpdateProgress(0, 0, total, "Descargando actualización..."));

            await using var src = await resp.Content.ReadAsStreamAsync(cancellationToken);
            await using (var dst = File.Create(tmpPath))
            {
                var buffer = new byte[81920];
                long read = 0;
                int lastPct = -1;
                var lastReport = DateTime.UtcNow;
                int n;
                while ((n = await src.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, n), cancellationToken);
                    read += n;

                    int pct = total > 0 ? (int)Math.Clamp(read * 100L / total, 0, 100) : 0;
                    var now = DateTime.UtcNow;
                    if (pct > lastPct || (now - lastReport).TotalMilliseconds >= 150 || (total > 0 && read >= total))
                    {
                        lastPct = pct;
                        lastReport = now;
                        progress?.Report(new AppUpdateProgress(pct, read, total, "Descargando actualización..."));
                    }
                }
            }

            progress?.Report(new AppUpdateProgress(100, total > 0 ? total : new FileInfo(tmpPath).Length, total, "Preparando instalador de Android..."));

            File.Move(tmpPath, apkPath, overwrite: true);

            await MainThread.InvokeOnMainThreadAsync(() => LaunchApkInstaller(apkPath));
            progress?.Report(new AppUpdateProgress(100, new FileInfo(apkPath).Length, total, "Instalador abierto. Sigue las instrucciones en pantalla."));
            return true;
        }
        catch (OperationCanceledException)
        {
            TryDelete(tmpPath);
            throw;
        }
        catch
        {
            TryDelete(tmpPath);
            return false;
        }
    }

    public bool TryLaunchDownloadedInstaller()
    {
        try
        {
            var apkPath = Path.Combine(FileSystem.CacheDirectory, "SonoCode_update.apk");
            if (!File.Exists(apkPath) || new FileInfo(apkPath).Length == 0)
                return false;

            MainThread.BeginInvokeOnMainThread(() => LaunchApkInstaller(apkPath));
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Ignore cleanup failure
        }
    }

    private static void LaunchApkInstaller(string apkPath)
    {
        var context = Platform.CurrentActivity ?? global::Android.App.Application.Context;
        var file = new JavaFile(apkPath);
        var uri = AndroidFileProvider.GetUriForFile(context, $"{context.PackageName}.fileProvider", file);

        var intent = new Intent(Intent.ActionView);
        intent.SetDataAndType(uri, "application/vnd.android.package-archive");
        intent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.NewTask);
        context.StartActivity(intent);
    }

    private static bool IsNewerVersion(string latest, string current)
    {
        if (Version.TryParse(NormalizeVersion(latest), out var vLatest)
            && Version.TryParse(NormalizeVersion(current), out var vCurrent))
        {
            return vLatest > vCurrent;
        }

        return false;
    }

    private static string NormalizeVersion(string v)
    {
        var parts = v.Split('-', '+')[0].Trim().Split('.', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length switch
        {
            1 => $"{parts[0]}.0.0",
            2 => $"{parts[0]}.{parts[1]}.0",
            _ => string.Join('.', parts.Take(4))
        };
    }
}
