using Android.App;
using Android.Content.PM;
using SonoCode.Platforms.Android.Services;

namespace SonoCode;

[Activity(
    Theme = "@style/Maui.SplashTheme",
    MainLauncher = true,
    LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    protected override void OnPause()
    {
        AndroidAudioPlayer.PauseAllActive();
        base.OnPause();
    }

    protected override void OnStop()
    {
        AndroidAudioPlayer.PauseAllActive();
        base.OnStop();
    }
}
