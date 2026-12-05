using BarcodeScanning;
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

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _viewModel.StopLiveScanCommand.Execute(null);
    }

    private void OnBarcodeDetected(object? sender, OnDetectionFinishedEventArg e)
    {
        var first = e.BarcodeResults?.FirstOrDefault(b => !string.IsNullOrWhiteSpace(b.RawValue));
        if (first is null || string.IsNullOrWhiteSpace(first.RawValue))
            return;

        MainThread.BeginInvokeOnMainThread(async () =>
        {
            await _viewModel.HandleLiveQrDetectedAsync(first.RawValue);
        });
    }

    private void OnSeekDragCompleted(object? sender, EventArgs e)
    {
        if (sender is Slider slider)
        {
            _viewModel.SeekToRatio(slider.Value);
        }
    }
}
