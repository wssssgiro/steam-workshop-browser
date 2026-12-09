using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Drawing;
using Microsoft.Web.WebView2.Core;
using SteamWorkshopBrowser.Helpers;
using SteamWorkshopBrowser.Models;
using SteamWorkshopBrowser.Services;
using SteamWorkshopBrowser.ViewModels;
using WinForms = System.Windows.Forms;

namespace SteamWorkshopBrowser;

public partial class MainWindow : Window
{
    private readonly AppServices _services;
    private readonly MainViewModel _viewModel;
    private readonly Queue<string> _pendingScripts = new();
    private string? _injectScript;
    private bool _webViewReady;
    private string? _pendingUrl;
    private string? _lastFailedUrl;
    private WinForms.NotifyIcon? _trayIcon;
    private bool _wasActiveDuringSession;

    public MainWindow(AppServices services, MainViewModel viewModel)
    {
        InitializeComponent();
        _services = services;
        _viewModel = viewModel;
        DataContext = viewModel;

        _viewModel.NavigateRequested += Navigate;
        _viewModel.ScriptRequested += QueueScript;
        _viewModel.OpenBatchImportRequested += ShowBatchImportWindow;
        _viewModel.ShowCartRequested += () =>
        {
            var settings = _services.Settings.Settings;
            if (!settings.CartVisible)
            {
                settings.CartVisible = true;
                ApplyLayout();
                PersistLayout(false);
            }
        };

        Loaded += OnLoaded;
        Closing += OnClosing;
        _services.Localization.LanguageChanged += OnLanguageChanged;

        ThemeService.Apply(_services.Settings.Settings.SelectedTheme);
        var palette = ThemeService.InspectPalette();
        _services.Log.Debug($"Тема: {_services.Settings.Settings.SelectedTheme}, кистей {palette.Total}, заморожено {palette.Frozen}.");

        _services.Log.EntryAdded += _ => Dispatcher.BeginInvoke(() =>
        {
            if (LogList.Items.Count > 0)
            {
                LogList.ScrollIntoView(LogList.Items[^1]);
            }
        });

        InitializeTrayIcon();
    }

    /// <summary>
    /// Иконка в трее + уведомление «очередь завершена», когда окно свернуто
    /// или скрыто и в момент старта загрузок что-то скачивалось.
    /// </summary>
    private void InitializeTrayIcon()
    {
        _trayIcon = new WinForms.NotifyIcon
        {
            Text = "Steam Workshop Browser",
            Visible = true
        };
        try
        {
            var exe = Environment.ProcessPath;
            if (exe is not null)
            {
                _trayIcon.Icon = System.Drawing.Icon.ExtractAssociatedIcon(exe);
            }
        }
        catch
        {
            // без иконки трей всё равно работает текстовой подсказкой
        }

        _trayIcon.DoubleClick += (_, _) =>
        {
            Show();
            WindowState = WindowState.Normal;
            Activate();
        };

        _services.Orchestrator.StateChanged += () => Dispatcher.BeginInvoke(() =>
        {
            var op = _services.Orchestrator;
            if (op.HasActive)
            {
                _wasActiveDuringSession = true;
            }
            else if (_wasActiveDuringSession)
            {
                _wasActiveDuringSession = false;
                ShowQueueFinishedNotification();
            }
        });
    }

    /// <summary>Показать balloon-уведомление о завершении очереди.</summary>
    private void ShowQueueFinishedNotification()
    {
        if (_trayIcon is null)
        {
            return;
        }

        var completed = _services.Orchestrator.CompletedCount;
        var failed = _services.Orchestrator.Items.Count(x => x.IsFinished && x.Status != DownloadStatus.Completed);
        _trayIcon.BalloonTipTitle = _services.Localization.Get("Tray_QueueFinishedTitle");
        _trayIcon.BalloonTipText = _services.Localization.Format("Tray_QueueFinished", completed, failed);
        _trayIcon.ShowBalloonTip(5000);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        DarkTitleBar.Apply(this);
        ApplyUiScale();
        ApplyLayout();
        await InitializeBrowserAsync();
    }

    /// <summary>
    /// Масштаб интерфейса: LayoutTransform на корневой сетке увеличивает
    /// (или уменьшает) все элементы окна, включая панели и текст.
    /// </summary>
    private void ApplyUiScale()
    {
        var settings = _services.Settings.Settings;
        var scale = Math.Clamp(settings.UiScale, 0.8, 1.6);
        settings.UiScale = scale;

        UiScaleTransform.ScaleX = scale;
        UiScaleTransform.ScaleY = scale;
        ZoomText.Text = Math.Round(scale * 100) + "%";
        ZoomText.ToolTip = _services.Localization.Get("Zoom_Tip");
    }

    private void ChangeUiScale(double delta)
    {
        var settings = _services.Settings.Settings;
        var next = Math.Round(Math.Clamp(settings.UiScale + delta, 0.8, 1.6), 1);
        if (Math.Abs(next - settings.UiScale) < 0.001)
        {
            return;
        }

        settings.UiScale = next;
        ApplyUiScale();
        _services.Settings.Save();
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => ChangeUiScale(0.1);

    private void ZoomOut_Click(object sender, RoutedEventArgs e) => ChangeUiScale(-0.1);

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if ((System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) == 0)
        {
            return;
        }

        switch (e.Key)
        {
            case System.Windows.Input.Key.OemPlus:
            case System.Windows.Input.Key.Add:
                ChangeUiScale(0.1);
                e.Handled = true;
                break;
            case System.Windows.Input.Key.OemMinus:
            case System.Windows.Input.Key.Subtract:
                ChangeUiScale(-0.1);
                e.Handled = true;
                break;
            case System.Windows.Input.Key.D0:
            case System.Windows.Input.Key.NumPad0:
                _services.Settings.Settings.UiScale = 1.0;
                ApplyUiScale();
                _services.Settings.Save();
                e.Handled = true;
                break;
        }
    }

    /// <summary>
    /// Применяет сохранённую раскладку: ширину навигации, сторону и ширину корзины.
    /// Панели можно тянуть за разделители и переносить кнопкой «⇄».
    /// </summary>
    private void ApplyLayout()
    {
        var settings = _services.Settings.Settings;

        NavColumn.Width = new GridLength(Math.Clamp(settings.NavWidth, 150, 360));

        var cartWidth = Math.Clamp(settings.CartWidth, 240, 640);
        var visible = settings.CartVisible;

        CartPanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        CartSplitter.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

        if (settings.CartDockedLeft)
        {
            CartPanel.SetValue(Grid.ColumnProperty, 0);
            BrowserPanel.SetValue(Grid.ColumnProperty, 2);
            CartPanel.Margin = new Thickness(0, 0, 8, 0);

            ColumnA.MinWidth = visible ? 240 : 0;
            ColumnA.MaxWidth = visible ? 640 : 0;
            ColumnB.MinWidth = 0;
            ColumnB.MaxWidth = double.PositiveInfinity;

            ColumnA.Width = visible ? new GridLength(cartWidth) : new GridLength(0);
            ColumnB.Width = new GridLength(1, GridUnitType.Star);
        }
        else
        {
            CartPanel.SetValue(Grid.ColumnProperty, 2);
            BrowserPanel.SetValue(Grid.ColumnProperty, 0);
            CartPanel.Margin = new Thickness(8, 0, 0, 0);

            ColumnA.MinWidth = 0;
            ColumnA.MaxWidth = double.PositiveInfinity;
            ColumnB.MinWidth = visible ? 240 : 0;
            ColumnB.MaxWidth = visible ? 640 : 0;

            ColumnA.Width = new GridLength(1, GridUnitType.Star);
            ColumnB.Width = visible ? new GridLength(cartWidth) : new GridLength(0);
        }

        CartToggleButton.ToolTip = _services.Localization.Get(visible ? "Cart_Hide" : "Cart_Show");
    }

    private void CaptureCartWidth()
    {
        var settings = _services.Settings.Settings;
        if (!settings.CartVisible)
        {
            return;
        }

        var width = settings.CartDockedLeft ? ColumnA.ActualWidth : ColumnB.ActualWidth;
        if (width >= 240)
        {
            settings.CartWidth = Math.Clamp(width, 240, 640);
        }
    }

    /// <summary>
    /// Сохраняет раскладку на диск. Ширину корзины нужно забирать из ActualWidth
    /// ДО перестройки колонок: после ApplyLayout() ActualWidth ещё держит старое
    /// значение (например, ширину браузера), и в настройки попадала бы чушь.
    /// Ширины сохраняем только при явном действии пользователя (перетаскивание
    /// разделителя), чтобы при закрытии окна не записать промежуточные значения.
    /// </summary>
    private void PersistLayout(bool captureWidths)
    {
        var settings = _services.Settings.Settings;

        if (captureWidths)
        {
            var navWidth = NavColumn.ActualWidth;
            if (navWidth >= 150)
            {
                settings.NavWidth = Math.Clamp(navWidth, 150, 360);
            }

            CaptureCartWidth();
        }

        _services.Settings.Save();
    }

    private void NavSplitter_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        PersistLayout(true);
    }

    private void CartSplitter_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        PersistLayout(true);
    }

    private void ToggleCart_Click(object sender, RoutedEventArgs e)
    {
        var settings = _services.Settings.Settings;
        CaptureCartWidth();
        settings.CartVisible = !settings.CartVisible;
        ApplyLayout();
        PersistLayout(false);
    }

    private void DockCart_Click(object sender, RoutedEventArgs e)
    {
        var settings = _services.Settings.Settings;
        CaptureCartWidth();
        settings.CartDockedLeft = !settings.CartDockedLeft;
        settings.CartVisible = true;
        ApplyLayout();
        PersistLayout(false);
    }

    private async Task InitializeBrowserAsync()
    {
        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(
                null,
                _services.Paths.WebViewDataDirectory);

            await Browser.EnsureCoreWebView2Async(environment);
            var core = Browser.CoreWebView2;

            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = true;
            core.Settings.AreDevToolsEnabled = true;
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.Settings.IsSwipeNavigationEnabled = false;
            core.Settings.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36 Edg/131.0.0.0";

            // Автоматический обход проверки возраста Steam (Age Gate 18+)
            try
            {
                var cookieManager = core.CookieManager;
                var expires = DateTime.Now.AddYears(5);
                foreach (var domain in new[] { ".steamcommunity.com", ".steampowered.com", "steamcommunity.com", "store.steampowered.com" })
                {
                    var c1 = cookieManager.CreateCookie("birthtime", "568022401", domain, "/");
                    c1.Expires = expires;
                    cookieManager.AddOrUpdateCookie(c1);

                    var c2 = cookieManager.CreateCookie("mature_content", "1", domain, "/");
                    c2.Expires = expires;
                    cookieManager.AddOrUpdateCookie(c2);

                    var c3 = cookieManager.CreateCookie("wants_mature_content", "1", domain, "/");
                    c3.Expires = expires;
                    cookieManager.AddOrUpdateCookie(c3);

                    var c4 = cookieManager.CreateCookie("lastagecheckage", "1-January-1988", domain, "/");
                    c4.Expires = expires;
                    cookieManager.AddOrUpdateCookie(c4);
                }
            }
            catch (Exception ex)
            {
                _services.Log.Debug("Не удалось установить куки возраста: " + ex.Message);
            }

            core.WebMessageReceived += OnWebMessageReceived;
            core.NavigationCompleted += OnNavigationCompleted;
            core.DOMContentLoaded += (_, _) => InjectScript();
            core.NewWindowRequested += OnNewWindowRequested;
            core.DownloadStarting += OnDownloadStarting;
            Browser.SourceChanged += (_, _) => UpdateAddress();

            _webViewReady = true;
            var initial = string.IsNullOrWhiteSpace(_viewModel.AddressText)
                ? "https://steamcommunity.com/workshop/"
                : _viewModel.AddressText;
            Navigate(initial);
            FlushPendingScripts();
        }
        catch (Exception ex)
        {
            _services.Log.Error("Не удалось инициализировать WebView2", ex);
            WebViewError.Visibility = Visibility.Visible;
            Browser.Visibility = Visibility.Collapsed;
        }
    }

    private void Navigate(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        url = ApplySteamLanguage(url);

        if (!_webViewReady || Browser.CoreWebView2 is null)
        {
            _pendingUrl = url;
            return;
        }

        try
        {
            Browser.CoreWebView2.Navigate(url);
        }
        catch (Exception ex)
        {
            _services.Log.Warn("Не удалось открыть адрес в WebView2: " + ex.Message);
        }
    }

    /// <summary>
    /// Steam показывает страницы на языке аккаунта/куки, а не на языке приложения.
    /// Добавляем параметр l=, чтобы страница мастерской совпадала с выбранным языком интерфейса.
    /// </summary>
    private string ApplySteamLanguage(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return url;
        }

        if (!uri.Host.Contains("steamcommunity.com", StringComparison.OrdinalIgnoreCase) &&
            !uri.Host.Contains("steampowered.com", StringComparison.OrdinalIgnoreCase))
        {
            return url;
        }

        var language = string.Equals(_services.Localization.Language, "en", StringComparison.OrdinalIgnoreCase)
            ? "english"
            : "russian";

        var builder = new UriBuilder(uri);
        var query = builder.Query.TrimStart('?');
        var parts = query
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => !p.StartsWith("l=", StringComparison.OrdinalIgnoreCase))
            .ToList();
        parts.Add("l=" + language);
        builder.Query = string.Join('&', parts);
        return builder.Uri.ToString();
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        UpdateAddress();
        UpdateNavigationButtons();

        if (!e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
        {
            _services.Log.Warn("WebView2: страница не загрузилась: " + e.WebErrorStatus);

            // Fallback: сетевой сбой (ConnectionAborted/Unknown и т.п.) —
            // предлагаем открыть страницу в системном браузере.
            var failedUrl = Browser.Source?.ToString();
            if (!string.IsNullOrWhiteSpace(failedUrl) && Uri.TryCreate(failedUrl, UriKind.Absolute, out var u))
            {
                _lastFailedUrl = u.ToString();
                SystemBrowserBar.Visibility = Visibility.Visible;
            }
        }

        var source = Browser.Source?.ToString();
        if (!string.IsNullOrWhiteSpace(source) &&
            (source.Contains("steamcommunity.com", StringComparison.OrdinalIgnoreCase) ||
             source.Contains("steampowered.com", StringComparison.OrdinalIgnoreCase)))
        {
            InjectScript();
            _viewModel.SendStateToBrowser();
        }
    }

    private void OpenSystemBrowser_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_lastFailedUrl)) return;
        try
        {
            Process.Start(new ProcessStartInfo(_lastFailedUrl) { UseShellExecute = true });
            _services.Log.Info("Открыто в системном браузере: " + _lastFailedUrl);
        }
        catch (Exception ex)
        {
            _services.Log.Warn("Не удалось открыть системный браузер: " + ex.Message);
        }
    }

    private void DismissSystemBrowserBar_Click(object sender, RoutedEventArgs e)
    {
        SystemBrowserBar.Visibility = Visibility.Collapsed;
    }

    private void UpdateAddress()
    {
        try
        {
            var source = Browser.Source?.ToString();
            if (!string.IsNullOrWhiteSpace(source) && source != "about:blank")
            {
                _viewModel.UpdateAddress(source);
            }
        }
        catch
        {
            // Источник может быть недоступен во время навигации.
        }

        UpdateNavigationButtons();
    }

    private void UpdateNavigationButtons()
    {
        try
        {
            BackButton.IsEnabled = Browser.CoreWebView2?.CanGoBack == true;
            ForwardButton.IsEnabled = Browser.CoreWebView2?.CanGoForward == true;
            RefreshButton.IsEnabled = Browser.CoreWebView2 is not null;
        }
        catch
        {
            // Игнорируем.
        }
    }

    private async void InjectScript()
    {
        if (!_webViewReady || Browser.CoreWebView2 is null)
        {
            return;
        }

        try
        {
            var uri = Browser.Source?.ToString();
            if (string.IsNullOrWhiteSpace(uri) ||
                (!uri.Contains("steamcommunity.com", StringComparison.OrdinalIgnoreCase) &&
                 !uri.Contains("steampowered.com", StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            _injectScript ??= LoadInjectionScript();
            if (string.IsNullOrWhiteSpace(_injectScript))
            {
                return;
            }

            await Browser.CoreWebView2.ExecuteScriptAsync(_injectScript);
        }
        catch (Exception ex)
        {
            _services.Log.Debug("Не удалось внедрить JS в страницу: " + ex.Message);
        }
    }

    private static string? LoadInjectionScript()
    {
        try
        {
            var assembly = Assembly.GetExecutingAssembly();
            using var stream = assembly.GetManifestResourceStream("SteamWorkshopBrowser.Resources.workshop-inject.js");
            if (stream is null)
            {
                return null;
            }

            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch
        {
            return null;
        }
    }

    private void QueueScript(string script)
    {
        if (string.IsNullOrWhiteSpace(script))
        {
            return;
        }

        if (!_webViewReady || Browser.CoreWebView2 is null)
        {
            _pendingScripts.Enqueue(script);
            return;
        }

        ExecuteScript(script);
    }

    private async void ExecuteScript(string script)
    {
        try
        {
            await Browser.CoreWebView2.ExecuteScriptAsync(script);
        }
        catch (Exception ex)
        {
            _services.Log.Debug("Ошибка скрипта WebView2: " + ex.Message);
        }
    }

    private void FlushPendingScripts()
    {
        while (_pendingScripts.Count > 0)
        {
            ExecuteScript(_pendingScripts.Dequeue());
        }

        if (_pendingUrl is not null)
        {
            var url = _pendingUrl;
            _pendingUrl = null;
            Navigate(url);
        }
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        _ = _viewModel.HandleWebMessageAsync(e.WebMessageAsJson);
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        var uri = e.Uri;
        if (string.IsNullOrWhiteSpace(uri))
        {
            return;
        }

        if (uri.Contains("steamcommunity.com", StringComparison.OrdinalIgnoreCase) ||
            uri.Contains("steampowered.com", StringComparison.OrdinalIgnoreCase) ||
            uri.Contains("smods.ru", StringComparison.OrdinalIgnoreCase) ||
            uri.Contains("modsbase.com", StringComparison.OrdinalIgnoreCase) ||
            uri.Contains("steamworkshop.download", StringComparison.OrdinalIgnoreCase) ||
            uri.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
            uri.EndsWith(".rar", StringComparison.OrdinalIgnoreCase) ||
            uri.EndsWith(".7z", StringComparison.OrdinalIgnoreCase))
        {
            Navigate(uri);
        }
        else
        {
            try
            {
                Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _services.Log.Warn("Не удалось открыть внешнюю ссылку: " + ex.Message);
            }
        }
    }

    private void ShowBatchImportWindow()
    {
        var vm = new BatchImportViewModel(_services, _viewModel.CurrentAppId, _viewModel.CurrentGameName);
        vm.NavigateToDownloadsRequested += () => _viewModel.SelectedTabIndex = 1;
        var window = new BatchImportWindow(vm) { Owner = this };
        window.ShowDialog();
        _viewModel.SendStateToBrowser();
    }

    private void OnDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        var rawName = Path.GetFileName(e.ResultFilePath);
        var ext = Path.GetExtension(rawName).ToLowerInvariant();

        if (ext is not (".zip" or ".rar" or ".7z" or ".bin" or ".gma" or ".mod"))
        {
            return;
        }

        var stagingDir = Path.Combine(_services.Paths.StagingDirectory, "browser-downloads");
        Directory.CreateDirectory(stagingDir);
        var targetFile = Path.Combine(stagingDir, $"{DateTime.Now.Ticks}_{rawName}");
        e.ResultFilePath = targetFile;
        e.Handled = true;

        var op = e.DownloadOperation;
        _viewModel.StatusMessage = _services.Localization.Format("Msg_BrowserDownloadStarting", rawName);

        op.StateChanged += async (_, _) =>
        {
            if (op.State == CoreWebView2DownloadState.Completed)
            {
                await InstallDownloadedArchiveAsync(targetFile, rawName).ConfigureAwait(true);
            }
            else if (op.State == CoreWebView2DownloadState.Interrupted)
            {
                _services.Log.Warn($"Загрузка файла {rawName} прервана: {op.InterruptReason}");
            }
        };
    }

    private async Task InstallDownloadedArchiveAsync(string archivePath, string rawFileName)
    {
        try
        {
            if (!File.Exists(archivePath))
            {
                return;
            }

            var appId = _viewModel.CurrentAppId;
            var gameName = _viewModel.CurrentGameName;
            var profile = _services.Settings.GetOrCreateProfile(appId, gameName);
            var destFolder = profile.DestinationFolder;

            if (string.IsNullOrWhiteSpace(destFolder))
            {
                destFolder = Path.Combine(_services.Paths.DefaultModsRoot, appId.ToString());
            }
            Directory.CreateDirectory(destFolder);

            var modBaseName = Path.GetFileNameWithoutExtension(rawFileName);
            modBaseName = Regex.Replace(modBaseName, @"\s*\(\d+\)$", "").Trim();
            if (string.IsNullOrWhiteSpace(modBaseName))
            {
                modBaseName = "Mod_" + DateTime.Now.Ticks;
            }

            var extractTemp = Path.Combine(_services.Paths.StagingDirectory, "extracted_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(extractTemp);

            var ext = Path.GetExtension(rawFileName).ToLowerInvariant();
            if (ext == ".zip")
            {
                ZipFile.ExtractToDirectory(archivePath, extractTemp, overwriteFiles: true);
            }
            else if (ext is ".gma" or ".bin")
            {
                GmaExtractor.Extract(archivePath, extractTemp);
            }

            var subDirs = Directory.GetDirectories(extractTemp);
            var rootFiles = Directory.GetFiles(extractTemp);

            string finalModDir;
            if (subDirs.Length == 1 && rootFiles.Length == 0)
            {
                var innerDirName = Path.GetFileName(subDirs[0]);
                finalModDir = Path.Combine(destFolder, innerDirName);
                FileSystemHelpers.MoveDirectoryContents(subDirs[0], finalModDir);
            }
            else
            {
                finalModDir = Path.Combine(destFolder, modBaseName);
                FileSystemHelpers.MoveDirectoryContents(extractTemp, finalModDir);
            }

            try { Directory.Delete(extractTemp, true); } catch { }
            try { File.Delete(archivePath); } catch { }

            if (appId == 4000 || _services.Presets.GetPreset(appId)?.UnpackGma == true)
            {
                GmaExtractor.TryExtractAllInDirectory(finalModDir);
            }

            if (_services.Presets.IsParadoxGame(appId))
            {
                var folderName = Path.GetFileName(finalModDir);
                _services.Presets.EnsureParadoxDescriptor(finalModDir, folderName, folderName, 0);
            }

            var size = DirectorySize(finalModDir);
            _services.History.Upsert(new HistoryEntry
            {
                PublishedFileId = 0,
                AppId = appId,
                GameName = gameName,
                Title = Path.GetFileName(finalModDir),
                FileSize = size,
                DownloadedAtUtc = DateTime.UtcNow,
                DestinationPath = finalModDir,
                Source = "Mirror"
            });

            _viewModel.Installed.ScanCommand.Execute(null);

            var successMsg = _services.Localization.Format("Msg_ModInstalledFromMirror", Path.GetFileName(finalModDir));
            _viewModel.StatusMessage = successMsg;
            _services.Log.Info($"Мод успешно установлен из зеркала: {finalModDir}");

            MessageBox.Show(
                successMsg,
                _services.Localization.Get("App_Title"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            _services.Log.Error($"Ошибка установки мода из зеркала ({rawFileName})", ex);
            _viewModel.StatusMessage = "Ошибка установки мода: " + ex.Message;
        }
    }

    private static long DirectorySize(string path)
    {
        try
        {
            var files = Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories);
            long total = 0;
            foreach (var file in files)
            {
                try
                {
                    total += new FileInfo(file).Length;
                }
                catch { }
            }
            return total;
        }
        catch
        {
            return 0;
        }
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        if (Browser.CoreWebView2?.CanGoBack == true)
        {
            Browser.CoreWebView2.GoBack();
        }
    }

    private void ForwardButton_Click(object sender, RoutedEventArgs e)
    {
        if (Browser.CoreWebView2?.CanGoForward == true)
        {
            Browser.CoreWebView2.GoForward();
        }
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Browser.CoreWebView2?.Reload();
        }
        catch (Exception ex)
        {
            _services.Log.Warn("Не удалось обновить страницу: " + ex.Message);
        }
    }

    private void GoButton_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.GoAddressCommand.Execute(null);
    }

    private void OpenWebViewRuntime_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://go.microsoft.com/fwlink/p/?LinkId=2124703")
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _services.Log.Warn("Не удалось открыть страницу WebView2 Runtime: " + ex.Message);
        }
    }

    private void OpenLogFile_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(_services.Log.LogFilePath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _services.Log.Warn("Не удалось открыть файл журнала: " + ex.Message);
        }
    }

    private void Window_DragOver(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private async void Window_Drop(object sender, System.Windows.DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            return;
        }

        var files = (string[])e.Data.GetData(DataFormats.FileDrop);
        if (files is null || files.Length == 0)
        {
            return;
        }

        foreach (var file in files)
        {
            var ext = Path.GetExtension(file).ToLowerInvariant();
            if (ext is ".zip" or ".rar" or ".bin" or ".gma" or ".mod")
            {
                await InstallDownloadedArchiveAsync(file, Path.GetFileName(file));
            }
        }
    }

    private async void InstallArchive_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = _services.Localization.Get("InstallArchive_DialogTitle"),
            Filter = "Архивы модов (*.zip;*.bin;*.gma)|*.zip;*.bin;*.gma|Все файлы (*.*)|*.*",
            Multiselect = true
        };

        if (dialog.ShowDialog(this) == true)
        {
            foreach (var file in dialog.FileNames)
            {
                await InstallDownloadedArchiveAsync(file, Path.GetFileName(file));
            }
        }
    }

    private void InstallArchiveMenuItem_Click(object sender, RoutedEventArgs e)
    {
        InstallArchive_Click(sender, e);
    }

    private void OnLanguageChanged()
    {
        ApplyUiScale();
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _viewModel.Login.CloseSilently();
        _services.Localization.LanguageChanged -= OnLanguageChanged;
        PersistLayout(false);

        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        try
        {
            Browser.Dispose();
        }
        catch
        {
            // WebView2 мог не инициализироваться.
        }
    }
}
