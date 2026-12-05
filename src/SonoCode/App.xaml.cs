#if ANDROID
using SonoCode.Platforms.Android.Services;
#endif

namespace SonoCode;

public partial class App : Application
{
    public App()
    {
        InitializeComponent();
        UserAppTheme = AppTheme.Dark;
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var window = new Window(new AppShell());
#if ANDROID
        window.Deactivated += (_, _) => AndroidAudioPlayer.PauseAllActive();
        window.Stopped += (_, _) => AndroidAudioPlayer.PauseAllActive();
#endif
        return window;
    }
}
