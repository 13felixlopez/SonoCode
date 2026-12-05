using BarcodeScanning;
using SkiaSharp.Views.Maui.Controls.Hosting;
using SonoCode.Core;
using SonoCode.Core.Interfaces;
using SonoCode.Platforms.Android.Services;
using SonoCode.ViewModels;
using SonoCode.Views;

namespace SonoCode;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .UseSkiaSharp()
            .UseBarcodeScanning();

        // Core engine
        builder.Services.AddSingleton<SonoCodeEngine>();

        // Android native services
        builder.Services.AddSingleton<IAudioProcessor, AndroidAudioProcessor>();
        builder.Services.AddSingleton<IGallerySaver, AndroidGallerySaver>();
        builder.Services.AddTransient<IAudioPlayer, AndroidAudioPlayer>();
        builder.Services.AddTransient<IAudioRecorder, AndroidAudioRecorder>();
        builder.Services.AddSingleton<IUserNotifier, AndroidUserNotifier>();
        builder.Services.AddSingleton<INeuralAudioEnhancer, OnnxAudioEnhancer>();
        builder.Services.AddSingleton<INeuralAudioCodec, SnacOnnxAudioCodec>();
        builder.Services.AddSingleton<IAudioVaultService, SupabaseAudioVaultService>();
        builder.Services.AddSingleton<IAppUpdateService, GitHubAppUpdateService>();

        // ViewModels & Pages
        builder.Services.AddTransient<CreateViewModel>();
        builder.Services.AddTransient<ScanViewModel>();
        builder.Services.AddTransient<CreatePage>();
        builder.Services.AddTransient<ScanPage>();

        return builder.Build();
    }
}
