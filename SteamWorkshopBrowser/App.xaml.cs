using System.Windows;
using Application = System.Windows.Application;
using System.Windows.Threading;
using SteamWorkshopBrowser.Services;
using SteamWorkshopBrowser.ViewModels;

namespace SteamWorkshopBrowser;

public partial class App : Application
{
    public static AppServices? Services { get; private set; }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        try
        {
            Services = new AppServices();
            Services.Localization.SetLanguage(Services.Settings.Settings.Language);
            Services.Log.Info("=== Steam Workshop Browser запущен ===");

            var viewModel = new MainViewModel(Services);
            var window = new MainWindow(Services, viewModel);
            MainWindow = window;
            window.Show();

            await viewModel.InitializeAsync();
        }
        catch (Exception ex)
        {
            Services?.Log.Error("Не удалось запустить приложение", ex);
            MessageBox.Show(
                "Не удалось запустить приложение.\n\n" + ex.Message,
                "Steam Workshop Browser",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            Services?.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(4));
        }
        catch
        {
            // Закрытие не должно падать.
        }

        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Services?.Log.Error("Необработанная ошибка интерфейса", e.Exception);
        MessageBox.Show(
            "Произошла ошибка, но приложение продолжит работу.\n\n" + e.Exception.Message,
            "Steam Workshop Browser",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
        e.Handled = true;
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Services?.Log.Error("Необработанная фоновая ошибка", e.Exception);
        e.SetObserved();
    }
}
