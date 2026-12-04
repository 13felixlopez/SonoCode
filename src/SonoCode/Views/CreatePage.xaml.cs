using SonoCode.ViewModels;

namespace SonoCode.Views;

public partial class CreatePage : ContentPage
{
    public CreatePage(CreateViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
    }
}
