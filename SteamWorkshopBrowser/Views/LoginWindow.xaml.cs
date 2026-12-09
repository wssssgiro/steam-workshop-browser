using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using SteamWorkshopBrowser.Helpers;
using SteamWorkshopBrowser.ViewModels;

namespace SteamWorkshopBrowser;

public partial class LoginWindow : Window
{
    private readonly LoginViewModel _viewModel;
    private bool _syncingPassword;

    public LoginWindow(LoginViewModel viewModel)
    {
        InitializeComponent();

        _viewModel = viewModel;
        DataContext = viewModel;

        _viewModel.CloseRequested += OnCloseRequested;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;

        Loaded += (_, _) => DarkTitleBar.Apply(this);
        Closing += OnClosing;

        SyncPasswordFromViewModel();
    }

    private void PasswordInput_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingPassword)
        {
            return;
        }

        _syncingPassword = true;
        try
        {
            _viewModel.Password = PasswordInput.Password;
        }
        finally
        {
            _syncingPassword = false;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(LoginViewModel.Password):
                SyncPasswordFromViewModel();
                break;

            case nameof(LoginViewModel.IsGuardPending):
                if (_viewModel.IsGuardPending)
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        GuardCodeInput.Focus();
                        GuardCodeInput.SelectAll();
                    });
                }

                break;
        }
    }

    private void SyncPasswordFromViewModel()
    {
        if (_syncingPassword)
        {
            return;
        }

        if (PasswordInput.Password == _viewModel.Password)
        {
            return;
        }

        _syncingPassword = true;
        try
        {
            PasswordInput.Password = _viewModel.Password ?? string.Empty;
        }
        finally
        {
            _syncingPassword = false;
        }
    }

    private void OnCloseRequested()
    {
        if (Dispatcher.CheckAccess())
        {
            Close();
        }
        else
        {
            Dispatcher.BeginInvoke(Close);
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        _viewModel.CloseRequested -= OnCloseRequested;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.CloseSilently();
    }
}
