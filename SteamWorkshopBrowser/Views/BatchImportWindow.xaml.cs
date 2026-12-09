using System.Windows;
using SteamWorkshopBrowser.ViewModels;

namespace SteamWorkshopBrowser;

public partial class BatchImportWindow : Window
{
    public BatchImportWindow(BatchImportViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;

        viewModel.RequestClose += success =>
        {
            DialogResult = success;
            Close();
        };
    }
}
