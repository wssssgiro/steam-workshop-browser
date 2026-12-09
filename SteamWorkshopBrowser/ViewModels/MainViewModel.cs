using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SteamWorkshopBrowser.Models;
using SteamWorkshopBrowser.Services;

namespace SteamWorkshopBrowser.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly AppServices _services;
    private bool _hasGame;

    public MainViewModel(AppServices services)
    {
        _services = services;

        Cart = new CartViewModel(services);
        Downloads = new DownloadsViewModel(services);
        Installed = new InstalledViewModel(services);
        Settings = new SettingsViewModel(services);
        History = new HistoryViewModel(services);
        Login = new LoginViewModel(services);

        Cart.StatusMessage += message => StatusMessage = message;
        Cart.DownloadsRequested += () => SelectedTabIndex = 1;
        History.DownloadsRequested += () => SelectedTabIndex = 1;
        Downloads.FindMirrorRequested += FindMirrorForJob;

        Installed.OpenWorkshopRequested += url =>
        {
            SelectedTabIndex = 0;
            NavigateRequested?.Invoke(url);
            AddressText = url;
        };

        Settings.LanguageChanged += OnLanguageChanged;
        Settings.StatusRequested += message => StatusMessage = message;

        Login.LoginStateChanged += () =>
        {
            RefreshLoginState();
            if (_services.Session.IsLoggedIn)
            {
                _services.Orchestrator.RetryWaitingForLogin();
            }
        };

        _services.Presets.AnonymousStatusChanged += (appId, status) =>
        {
            if (appId == CurrentAppId)
            {
                System.Windows.Application.Current?.Dispatcher.InvokeAsync(() => UpdateAnonymousSupport(appId));
            }
        };

        _services.Cart.Changed += OnCartChanged;
        _services.Orchestrator.StateChanged += () =>
        {
            DownloadsSummary = Downloads.Summary;
            OnPropertyChanged(nameof(DownloadsSummary));
        };

        CurrentGameName = _services.Localization.Get("Header_NoGame");
        AddressText = "https://steamcommunity.com/workshop/";
        RefreshNavItems();
        RefreshLoginState();
    }

    public List<ChoiceOption<int>> NavItems { get; private set; } = new();

    public CartViewModel Cart { get; }
    public DownloadsViewModel Downloads { get; }
    public InstalledViewModel Installed { get; }
    public SettingsViewModel Settings { get; }
    public HistoryViewModel History { get; }
    public LoginViewModel Login { get; }
    public LogService Log => _services.Log;

    public ObservableCollection<GameSearchResult> GameResults { get; } = new();

    [ObservableProperty]
    private string _gameSearchText = string.Empty;

    [ObservableProperty]
    private bool _isGameSearchOpen;

    [ObservableProperty]
    private bool _isSearching;

    [ObservableProperty]
    private uint _currentAppId;

    [ObservableProperty]
    private string _currentGameName = string.Empty;

    [ObservableProperty]
    private string _addressText = string.Empty;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private int _selectedTabIndex;

    [ObservableProperty]
    private bool _isLoggedIn;

    [ObservableProperty]
    private string _loginStatusText = string.Empty;

    [ObservableProperty]
    private string _accountName = string.Empty;

    [ObservableProperty]
    private string _downloadsSummary = string.Empty;

    [ObservableProperty]
    private AnonymousSupport _anonymousSupport = AnonymousSupport.Unknown;

    [ObservableProperty]
    private string _anonymousSupportText = string.Empty;

    [ObservableProperty]
    private string _anonymousSupportTooltip = string.Empty;

    public string AppVersion => _services.Updates.CurrentVersion;

    public bool HasGame => _hasGame;

    public string WorkshopUrl => CurrentAppId != 0
        ? $"https://steamcommunity.com/app/{CurrentAppId}/workshop/"
        : "https://steamcommunity.com/workshop/";

    public event Action<string>? NavigateRequested;
    public event Action<string>? ScriptRequested;
    public event Action? OpenBatchImportRequested;
    public event Action? ShowCartRequested;

    public async Task InitializeAsync()
    {
        var last = _services.Settings.Settings.LastAppId;
        if (uint.TryParse(last, NumberStyles.Integer, CultureInfo.InvariantCulture, out var appId) && appId != 0)
        {
            var profile = _services.Settings.GetOrCreateProfile(appId, string.Empty);
            var name = string.IsNullOrWhiteSpace(profile.GameName)
                ? await _services.Api.GetAppNameAsync(appId, _services.Localization.Language).ConfigureAwait(true)
                : profile.GameName;
            ApplyGame(appId, name, navigate: false);
        }

        Settings.SetGame(CurrentAppId, CurrentGameName);

        _ = Task.Run(async () =>
        {
            try
            {
                var restored = await _services.Session.TryRestoreAsync().ConfigureAwait(false);
                if (restored)
                {
                    System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                    {
                        RefreshLoginState();
                        _services.Orchestrator.RetryWaitingForLogin();
                    });
                }
            }
            catch (Exception ex)
            {
                _services.Log.Warn("Восстановление входа Steam не удалось: " + ex.Message);
            }
        });
    }

    [RelayCommand]
    private async Task SearchGamesAsync()
    {
        var term = GameSearchText.Trim();
        if (term.Length == 0)
        {
            StatusMessage = _services.Localization.Get("Msg_SearchEmpty");
            return;
        }

        IsSearching = true;
        try
        {
            var results = await _services.Api
                .SearchGamesAsync(term, _services.Localization.Language)
                .ConfigureAwait(true);

            GameResults.Clear();
            foreach (var result in results.Take(12))
            {
                GameResults.Add(result);
            }

            IsGameSearchOpen = GameResults.Count > 0;
            if (GameResults.Count == 0)
            {
                StatusMessage = _services.Localization.Get("Msg_GameNotFound");
            }
        }
        catch (Exception ex)
        {
            StatusMessage = _services.Localization.Format("Msg_SearchFailed", ex.Message);
        }
        finally
        {
            IsSearching = false;
        }
    }

    [RelayCommand]
    private void SelectGame(GameSearchResult? game)
    {
        if (game is null)
        {
            return;
        }

        ApplyGame(game.AppId, game.Name, navigate: true);
        IsGameSearchOpen = false;
        GameSearchText = game.Name;
        StatusMessage = _services.Localization.Format("Msg_GameSelected", game.Name, game.AppId);
    }

    private void ApplyGame(uint appId, string name, bool navigate)
    {
        CurrentAppId = appId;
        CurrentGameName = name;
        _hasGame = true;
        OnPropertyChanged(nameof(HasGame));
        OnPropertyChanged(nameof(WorkshopUrl));

        UpdateAnonymousSupport(appId);

        var profile = _services.Settings.GetOrCreateProfile(appId, name);
        _services.Settings.Settings.LastAppId = appId.ToString(CultureInfo.InvariantCulture);
        _services.Settings.Save();

        Cart.CurrentGameName = name;
        Settings.SetGame(appId, name);
        Installed.SetGame(appId, name);
        AddressText = $"https://steamcommunity.com/app/{appId}/workshop/";

        SendScript($"window.swb && window.swb.setAppId({appId});");
        SendStateToBrowser();

        if (navigate)
        {
            SelectedTabIndex = 0;
            NavigateRequested?.Invoke(AddressText);
        }
    }

    private void UpdateAnonymousSupport(uint appId)
    {
        var status = _services.Presets.GetAnonymousStatus(appId);
        AnonymousSupport = status;
        switch (status)
        {
            case AnonymousSupport.Allowed:
                AnonymousSupportText = _services.Localization.Get("Anon_Supported");
                AnonymousSupportTooltip = _services.Localization.Get("Anon_Supported_Tip");
                break;
            case AnonymousSupport.Blocked:
                AnonymousSupportText = _services.Localization.Get("Anon_Blocked");
                AnonymousSupportTooltip = _services.Localization.Get("Anon_Blocked_Tip");
                break;
            default:
                AnonymousSupportText = _services.Localization.Get("Anon_Unknown");
                AnonymousSupportTooltip = _services.Localization.Get("Anon_Unknown_Tip");
                break;
        }
    }

    [RelayCommand]
    private async Task PasteLinkAsync()
    {
        try
        {
            var text = System.Windows.Clipboard.GetText()?.Trim();
            if (string.IsNullOrWhiteSpace(text))
            {
                StatusMessage = _services.Localization.Get("Msg_ClipboardEmpty");
                return;
            }

            ulong modId = 0;
            var match = Regex.Match(text, @"(?:id=|\/sharedfiles\/filedetails\/\?id=)(\d+)", RegexOptions.IgnoreCase);
            if (match.Success && ulong.TryParse(match.Groups[1].Value, out var parsed))
            {
                modId = parsed;
            }
            else if (ulong.TryParse(text, out var directId) && directId > 1000)
            {
                modId = directId;
            }

            if (modId == 0)
            {
                StatusMessage = _services.Localization.Get("Msg_InvalidModLink");
                return;
            }

            var targetUrl = $"https://steamcommunity.com/sharedfiles/filedetails/?id={modId}";
            SelectedTabIndex = 0;
            NavigateRequested?.Invoke(targetUrl);
            AddressText = targetUrl;

            var outcome = await _services.Cart.AddModAsync(
                modId,
                CurrentAppId == 0 ? null : CurrentAppId,
                Cart.IncludeDependencies,
                Array.Empty<ulong>(),
                CurrentGameName).ConfigureAwait(true);

            var textMsg = _services.Localization.Format("Msg_CartAdded", outcome.AddedCount, outcome.SkippedCount, outcome.FailedCount);
            StatusMessage = textMsg;
            SendToast(textMsg, outcome.FailedCount > 0 && outcome.AddedCount == 0 ? "error" : "ok");
            SendStateToBrowser();
            ShowCartRequested?.Invoke();
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
        }
    }

    [RelayCommand]
    private void GoAddress()
    {
        var address = AddressText?.Trim();
        if (string.IsNullOrWhiteSpace(address))
        {
            return;
        }

        if (!address.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !address.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            address = "https://steamcommunity.com/" + address.TrimStart('/');
            AddressText = address;
        }

        SelectedTabIndex = 0;
        NavigateRequested?.Invoke(address);
    }

    [RelayCommand]
    private void OpenWorkshop()
    {
        if (!_hasGame)
        {
            StatusMessage = _services.Localization.Get("Msg_SelectGame");
        }

        // Кнопка доступна с любой вкладки — сначала показываем браузер.
        SelectedTabIndex = 0;
        NavigateRequested?.Invoke(WorkshopUrl);
        AddressText = WorkshopUrl;
    }

    [RelayCommand]
    private void OpenSkymods()
    {
        var targetUrl = GetMirrorSearchUrl(CurrentAppId, 0, CurrentGameName);
        SelectedTabIndex = 0;
        NavigateRequested?.Invoke(targetUrl);
        AddressText = targetUrl;
        StatusMessage = _services.Localization.Format("Msg_MirrorOpened", CurrentGameName);
    }

    [RelayCommand]
    private void OpenBatchImport()
    {
        OpenBatchImportRequested?.Invoke();
    }

    [RelayCommand]
    public void FindMirrorForJob(DownloadJobItem? item)
    {
        if (item is null)
        {
            return;
        }

        SelectedTabIndex = 0;
        var targetUrl = GetMirrorSearchUrl(item.AppId != 0 ? item.AppId : CurrentAppId, item.Id, item.Title);
        NavigateRequested?.Invoke(targetUrl);
        AddressText = targetUrl;
        StatusMessage = _services.Localization.Format("Msg_MirrorOpened", item.Title);
    }

    [RelayCommand]
    public void OpenMirrorForFirstWaiting()
    {
        var first = Downloads.Items.FirstOrDefault(x => x.IsBlockedByValve);
        if (first is not null)
        {
            FindMirrorForJob(first);
        }
    }

    [RelayCommand]
    public void OpenMirrorExternal(DownloadJobItem? item)
    {
        if (item is null)
        {
            return;
        }

        var targetUrl = GetMirrorSearchUrl(item.AppId != 0 ? item.AppId : CurrentAppId, item.Id, item.Title);
        try
        {
            Process.Start(new ProcessStartInfo(targetUrl) { UseShellExecute = true });
            StatusMessage = _services.Localization.Format("Msg_MirrorOpened", item.Title);
        }
        catch (Exception ex)
        {
            _services.Log.Warn("Не удалось открыть внешнее зеркало: " + ex.Message);
        }
    }

    [RelayCommand]
    public void SearchGoogleForMod(DownloadJobItem? item)
    {
        if (item is null) return;
        var query = CleanTitleForSearch(item.Title);
        if (string.IsNullOrWhiteSpace(query)) query = item.Id.ToString();
        var url = $"https://www.google.com/search?q={Uri.EscapeDataString(query + " modsbase download")}";
        try
        {
            SelectedTabIndex = 0;
            NavigateRequested?.Invoke(url);
            AddressText = url;
            StatusMessage = _services.Localization.Format("Msg_MirrorOpened", item.Title);
        }
        catch (Exception ex)
        {
            _services.Log.Warn("Не удалось открыть поиск Google: " + ex.Message);
        }
    }

    [RelayCommand]
    public void SearchYandexForMod(DownloadJobItem? item)
    {
        if (item is null) return;
        var query = CleanTitleForSearch(item.Title);
        if (string.IsNullOrWhiteSpace(query)) query = item.Id.ToString();
        var url = $"https://yandex.ru/search/?text={Uri.EscapeDataString(query + " скачать мод zip")}";
        try
        {
            SelectedTabIndex = 0;
            NavigateRequested?.Invoke(url);
            AddressText = url;
            StatusMessage = _services.Localization.Format("Msg_MirrorOpened", item.Title);
        }
        catch (Exception ex)
        {
            _services.Log.Warn("Не удалось открыть поиск Яндекс: " + ex.Message);
        }
    }

    [RelayCommand]
    public void SearchParadoxForMod(DownloadJobItem? item)
    {
        if (item is null) return;
        var query = CleanTitleForSearch(item.Title);
        var gameSlug = (item.AppId != 0 ? item.AppId : CurrentAppId) switch
        {
            1158310 => "ck3",
            281990 => "stellaris",
            394360 => "hoi4",
            _ => null
        };

        var url = gameSlug is not null
            ? $"https://mods.paradoxinteractive.com/games/{gameSlug}?search={Uri.EscapeDataString(query)}"
            : $"https://www.google.com/search?q={Uri.EscapeDataString(query + " paradox mods")}";

        try
        {
            SelectedTabIndex = 0;
            NavigateRequested?.Invoke(url);
            AddressText = url;
            StatusMessage = _services.Localization.Format("Msg_MirrorOpened", item.Title);
        }
        catch (Exception ex)
        {
            _services.Log.Warn("Не удалось открыть Paradox Mods: " + ex.Message);
        }
    }

    [RelayCommand]
    public void OpenSkymodsForMod(DownloadJobItem? item)
    {
        if (item is null) return;
        var query = CleanTitleForSearch(item.Title);
        var url = !string.IsNullOrWhiteSpace(query)
            ? $"https://catalogue.smods.ru/?s={Uri.EscapeDataString(query)}"
            : $"https://catalogue.smods.ru/?s={item.Id}";

        try
        {
            SelectedTabIndex = 0;
            NavigateRequested?.Invoke(url);
            AddressText = url;
            StatusMessage = _services.Localization.Format("Msg_MirrorOpened", item.Title);
        }
        catch (Exception ex)
        {
            _services.Log.Warn("Не удалось открыть Skymods: " + ex.Message);
        }
    }

    public static string GetMirrorSearchUrl(uint appId, ulong modId, string title)
    {
        var cleanTitle = CleanTitleForSearch(title);

        // Поиск на Modsbase через Google напрямую (минуя Cloudflare и Skymods)
        if (!string.IsNullOrWhiteSpace(cleanTitle))
        {
            return $"https://www.google.com/search?q={Uri.EscapeDataString(cleanTitle + " modsbase download")}";
        }

        if (modId > 0)
        {
            return $"https://www.google.com/search?q={Uri.EscapeDataString(modId + " modsbase download")}";
        }

        return "https://www.google.com/";
    }

    private static string CleanTitleForSearch(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return string.Empty;
        }

        var cleaned = Regex.Replace(title, @"\[.*?\]|\(.*?\)", " ").Trim();
        cleaned = Regex.Replace(cleaned, @"[\-_\|:]+$", "").Trim();
        cleaned = Regex.Replace(cleaned, @"\s+", " ").Trim();

        return string.IsNullOrWhiteSpace(cleaned) ? title.Trim() : cleaned;
    }



    [RelayCommand]
    private void SelectTab(object? parameter)
    {
        if (parameter is int index)
        {
            SelectedTabIndex = index;
        }
        else if (int.TryParse(parameter?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            SelectedTabIndex = parsed;
        }
    }

    partial void OnSelectedTabIndexChanged(int value)
    {
        if (value == 2)
        {
            Installed.ScanCommand.Execute(null);
        }
        else if (value == 3)
        {
            History.ReloadCommand.Execute(null);
        }
    }

    public void UpdateAddress(string address)
    {
        if (!string.IsNullOrWhiteSpace(address))
        {
            AddressText = address;
        }
    }

    public async Task HandleWebMessageAsync(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var type = root.TryGetProperty("type", out var typeElement) ? typeElement.GetString() : null;

            switch (type)
            {
                case "ready":
                    SendStateToBrowser();
                    break;

                case "add":
                {
                    var id = GetUInt64(root, "id");
                    if (id == 0)
                    {
                        return;
                    }

                    var appId = GetUInt32(root, "appId");
                    if (appId == 0)
                    {
                        appId = CurrentAppId;
                    }

                    var includeDependencies = GetBool(root, "includeDependencies") || Cart.IncludeDependencies;
                    var required = new List<ulong>();
                    if (root.TryGetProperty("required", out var requiredArray) && requiredArray.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var value in requiredArray.EnumerateArray())
                        {
                            if (value.TryGetUInt64(out var requiredId) && requiredId > 0)
                            {
                                required.Add(requiredId);
                            }
                        }
                    }

                    var outcome = await _services.Cart.AddModAsync(
                        id,
                        appId == 0 ? null : appId,
                        includeDependencies,
                        required,
                        CurrentGameName).ConfigureAwait(true);

                    var text = _services.Localization.Format(
                        "Msg_CartAdded", outcome.AddedCount, outcome.SkippedCount, outcome.FailedCount);
                    StatusMessage = text;
                    SendToast(text, outcome.FailedCount > 0 && outcome.AddedCount == 0 ? "error" : "ok");
                    SendStateToBrowser();
                    break;
                }

                case "addCollection":
                {
                    var id = GetUInt64(root, "id");
                    if (id == 0)
                    {
                        return;
                    }

                    var appId = GetUInt32(root, "appId");
                    if (appId == 0)
                    {
                        appId = CurrentAppId;
                    }

                    var outcome = await _services.Cart.AddCollectionAsync(
                        id,
                        appId == 0 ? null : appId,
                        CurrentGameName).ConfigureAwait(true);
                    var text = _services.Localization.Format(
                        "Msg_CartAdded", outcome.AddedCount, outcome.SkippedCount, outcome.FailedCount);
                    StatusMessage = text;
                    SendToast(text, outcome.FailedCount > 0 && outcome.AddedCount == 0 ? "error" : "ok");
                    SendStateToBrowser();
                    break;
                }

                case "openCart":
                    SelectedTabIndex = 0;
                    ShowCartRequested?.Invoke();
                    StatusMessage = _services.Localization.FormatPlural("Cart_Count", _services.Cart.Count);
                    break;

                case "openMirror":
                {
                    var id = GetUInt64(root, "id");
                    var appId = GetUInt32(root, "appId");
                    if (appId == 0) appId = CurrentAppId;
                    var url = GetMirrorSearchUrl(appId, id, string.Empty);
                    SelectedTabIndex = 0;
                    NavigateRequested?.Invoke(url);
                    AddressText = url;
                    StatusMessage = _services.Localization.Format("Msg_MirrorOpened", id.ToString());
                    break;
                }

                case "toast":
                {
                    var text = root.TryGetProperty("text", out var textElement) ? textElement.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        StatusMessage = text;
                    }

                    break;
                }
            }
        }
        catch (Exception ex)
        {
            _services.Log.Warn("Ошибка сообщения из WebView2: " + ex.Message);
        }
    }

    public void SendStateToBrowser()
    {
        var labels = JsonSerializer.Serialize(_services.Localization.GetJsLabels());
        SendScript($"window.swb && window.swb.setLabels({labels});");
        SendScript($"window.swb && window.swb.setAppId({CurrentAppId});");

        var cart = _services.Cart.Items.Select(x => new
        {
            id = x.Id,
            title = x.Title
        });
        var json = JsonSerializer.Serialize(cart);
        SendScript($"window.swb && window.swb.setCart({json});");
    }

    private void OnCartChanged()
    {
        SendStateToBrowser();
        StatusMessage = _services.Localization.FormatPlural("Cart_Count", _services.Cart.Count);
    }

    private void RefreshLoginState()
    {
        IsLoggedIn = false;
        AccountName = string.Empty;
        LoginStatusText = string.Empty;
        DownloadsSummary = Downloads.Summary;
        OnPropertyChanged(nameof(DownloadsSummary));
    }

    private void RefreshNavItems()
    {
        var index = SelectedTabIndex;
        NavItems = new List<ChoiceOption<int>>
        {
            new() { Value = 0, Label = _services.Localization.Get("Nav_Browser") },
            new() { Value = 1, Label = _services.Localization.Get("Nav_Downloads") },
            new() { Value = 2, Label = _services.Localization.Get("Nav_Installed") },
            new() { Value = 3, Label = _services.Localization.Get("Nav_History") },
            new() { Value = 4, Label = _services.Localization.Get("Nav_Settings") },
            new() { Value = 5, Label = _services.Localization.Get("Nav_Log") }
        };
        OnPropertyChanged(nameof(NavItems));
        SelectedTabIndex = index;
    }

    private void OnLanguageChanged()
    {
        if (!_hasGame)
        {
            CurrentGameName = _services.Localization.Get("Header_NoGame");
        }

        RefreshNavItems();
        RefreshLoginState();
        Downloads.RefreshTexts();
        Installed.RefreshTexts();
        History.RefreshTexts();
        Settings.RefreshTexts();
        Cart.RefreshTexts();
        Cart.CurrentGameName = CurrentGameName;
        SendStateToBrowser();
        StatusMessage = _services.Localization.Get("Settings_Saved");
    }

    private void SendToast(string text, string kind)
    {
        var jsonText = JsonSerializer.Serialize(text);
        var jsonKind = JsonSerializer.Serialize(kind);
        SendScript($"window.swb && window.swb.showToast({jsonText}, {jsonKind});");
    }

    private void SendScript(string script)
    {
        try
        {
            ScriptRequested?.Invoke(script);
        }
        catch (Exception ex)
        {
            _services.Log.Warn("Не удалось отправить скрипт в браузер: " + ex.Message);
        }
    }

    private static ulong GetUInt64(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value))
        {
            return 0;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetUInt64(out var number) => number,
            JsonValueKind.String when ulong.TryParse(value.GetString(), out var parsed) => parsed,
            _ => 0
        };
    }

    private static uint GetUInt32(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value))
        {
            return 0;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetUInt32(out var number) => number,
            JsonValueKind.String when uint.TryParse(value.GetString(), out var parsed) => parsed,
            _ => 0
        };
    }

    private static bool GetBool(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) &&
           (value.ValueKind == JsonValueKind.True ||
            (value.ValueKind == JsonValueKind.String && bool.TryParse(value.GetString(), out var parsed) && parsed));
}
