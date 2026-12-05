namespace SonoCode.Controls;

public partial class SonoHeaderView : ContentView
{
    public static readonly BindableProperty SectionBadgeProperty = BindableProperty.Create(
        nameof(SectionBadge),
        typeof(string),
        typeof(SonoHeaderView),
        string.Empty);

    public static readonly BindableProperty SubtitleProperty = BindableProperty.Create(
        nameof(Subtitle),
        typeof(string),
        typeof(SonoHeaderView),
        string.Empty);

    public string SectionBadge
    {
        get => (string)GetValue(SectionBadgeProperty);
        set => SetValue(SectionBadgeProperty, value);
    }

    public string Subtitle
    {
        get => (string)GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }

    public SonoHeaderView()
    {
        InitializeComponent();
    }

    private async void OnCheckUpdateTapped(object? sender, TappedEventArgs e)
    {
        if (Shell.Current is AppShell shell)
        {
            await shell.CheckForUpdatesAsync(silentIfUpToDate: false);
        }
    }
}
