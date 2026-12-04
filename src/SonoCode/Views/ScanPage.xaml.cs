using SonoCode.ViewModels;

namespace SonoCode.Views;

public partial class ScanPage : ContentPage
{
    private readonly ScanViewModel _viewModel;

    public ScanPage(ScanViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        BindingContext = viewModel;
    }

    private void OnSeekDragCompleted(object? sender, EventArgs e)
    {
        if (sender is Slider slider)
        {
            _viewModel.SeekToRatio(slider.Value);
        }
    }
}
