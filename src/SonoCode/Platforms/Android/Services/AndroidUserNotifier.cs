using Android.Widget;
using SonoCode.Core.Interfaces;

namespace SonoCode.Platforms.Android.Services;

public sealed class AndroidUserNotifier : IUserNotifier
{
    public void ShowNotification(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;

        MainThread.BeginInvokeOnMainThread(() =>
        {
            Toast.MakeText(global::Android.App.Application.Context, message, ToastLength.Long)?.Show();
        });
    }
}
