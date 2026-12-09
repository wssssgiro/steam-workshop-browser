using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using SteamWorkshopBrowser.Models;
using SteamWorkshopBrowser.Services;

namespace SteamWorkshopBrowser.ViewModels;

public sealed class ChoiceOption<T> : System.ComponentModel.INotifyPropertyChanged
{
    private string _label = string.Empty;

    public required T Value { get; init; }

    /// <summary>Подпись можно менять на месте при смене языка, не пересоздавая список.</summary>
    public required string Label
    {
        get => _label;
        set
        {
            if (_label == value)
            {
                return;
            }

            _label = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Label)));
        }
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// ComboBox в кастомном шаблоне показывает SelectionBoxItem напрямую,
    /// поэтому без ToString() в поле выбора отображалось имя типа.
    /// </summary>
    public override string ToString() => Label;
}

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly AppServices _services;
    private uint _currentAppId;

    public SettingsViewModel(AppServices services)
    {
        _services = services;
        var settings = services.Settings.Settings;

        _selectedLanguage = settings.Language;
        _selectedTheme = string.Equals(settings.SelectedTheme, "light", StringComparison.OrdinalIgnoreCase) ? "light" : "dark";
        _maxParallelDownloads = settings.MaxParallelDownloads;
        _maxRetries = settings.MaxRetries;
        _selectedEngine = settings.DownloadEngine;
        _addDependenciesByDefault = settings.AddDependenciesByDefault;
        _selectedFolderNaming = settings.DefaultFolderNaming;
        _moveAfterDownload = settings.DefaultMoveAfterDownload;
        _steamCmdPath = settings.SteamCmdPath ?? string.Empty;
        _gitHubRepo = settings.GitHubRepo;
        _currentVersion = services.Updates.CurrentVersion;

        BuildLanguages();
        RebuildOptions();
    }

    /// <summary>
    /// Список языков создаётся один раз: если пересоздавать его во время выбора,
    /// ComboBox теряет SelectedValue и смена языка молча откатывается.
    /// </summary>
    private void BuildLanguages()
    {
        Languages = new List<ChoiceOption<string>>
        {
            new() { Value = "ru", Label = "Русский" },
            new() { Value = "en", Label = "English" }
        };
    }

    public List<ChoiceOption<string>> Languages { get; private set; } = new();

    /// <summary>
    /// Списки создаются один раз и живут всё время работы. Подписи меняются на месте:
    /// замена ItemsSource заставляла ComboBox терять выбранное значение.
    /// </summary>
    public System.Collections.ObjectModel.ObservableCollection<ChoiceOption<string>> Themes { get; } = new()
    {
        new() { Value = "dark", Label = "Dark" },
        new() { Value = "light", Label = "Light" }
    };

    public System.Collections.ObjectModel.ObservableCollection<ChoiceOption<DownloadEngine>> Engines { get; } = new()
    {
        new() { Value = DownloadEngine.Auto, Label = "Auto" },
        new() { Value = DownloadEngine.SteamKit, Label = "SteamKit" },
        new() { Value = DownloadEngine.SteamCmd, Label = "SteamCmd" },
        new() { Value = DownloadEngine.DirectUrl, Label = "DirectUrl" }
    };

    public System.Collections.ObjectModel.ObservableCollection<ChoiceOption<FolderNamingMode>> FolderNamings { get; } = new()
    {
        new() { Value = FolderNamingMode.Title, Label = "Title" },
        new() { Value = FolderNamingMode.ModId, Label = "ModId" }
    };

    private string _selectedLanguage = "ru";
    private string _selectedTheme = "dark";

    /// <summary>
    /// При смене ItemsSource ComboBox кратковременно записывает в SelectedValue пустое
    /// значение. Без защиты это обнуляло выбор, и язык/тема «слетали» после сохранения.
    /// </summary>
    public string SelectedLanguage
    {
        get => _selectedLanguage;
        set
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            if (SetProperty(ref _selectedLanguage, value))
            {
                ApplyLanguageSelection(value);
            }
        }
    }

    public string SelectedTheme
    {
        get => _selectedTheme;
        set
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            if (SetProperty(ref _selectedTheme, value))
            {
                ApplyThemeSelection(value);
            }
        }
    }

    [ObservableProperty]
    private int _maxParallelDownloads = 2;

    [ObservableProperty]
    private int _maxRetries = 3;

    [ObservableProperty]
    private DownloadEngine _selectedEngine = DownloadEngine.Auto;

    [ObservableProperty]
    private bool _addDependenciesByDefault = true;

    [ObservableProperty]
    private FolderNamingMode _selectedFolderNaming = FolderNamingMode.Title;

    [ObservableProperty]
    private bool _moveAfterDownload = true;

    [ObservableProperty]
    private string _steamCmdPath = string.Empty;

    [ObservableProperty]
    private string _gameFolder = string.Empty;

    [ObservableProperty]
    private string _currentGameName = string.Empty;

    [ObservableProperty]
    private string _currentVersion = string.Empty;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _isCheckingUpdate;

    [ObservableProperty]
    private bool _hasPreset;

    [ObservableProperty]
    private string _presetDescription = string.Empty;

    [ObservableProperty]
    private string _presetRecommendedPath = string.Empty;

    [ObservableProperty]
    private string _gitHubRepo = string.Empty;

    [ObservableProperty]
    private bool _hasUpdate;

    [ObservableProperty]
    private string? _updateUrl;

    public string VersionText => _services.Localization.Format("Settings_CurrentVersion", CurrentVersion);

    public bool HasGame => _currentAppId != 0;

    public string ModsRoot => _services.Paths.DefaultModsRoot;

    public event Action? LanguageChanged;
    public event Action<string>? StatusRequested;

    public void SetGame(uint appId, string gameName)
    {
        _currentAppId = appId;
        CurrentGameName = gameName;
        if (appId == 0)
        {
            GameFolder = string.Empty;
            HasPreset = false;
            PresetDescription = string.Empty;
            PresetRecommendedPath = string.Empty;
        }
        else
        {
            var profile = _services.Settings.GetOrCreateProfile(appId, gameName);
            var preset = _services.Presets.GetPreset(appId);
            HasPreset = preset is not null && !string.IsNullOrWhiteSpace(preset.RecommendedPath);
            PresetDescription = preset?.Description ?? string.Empty;
            PresetRecommendedPath = preset?.RecommendedPath ?? string.Empty;

            // Если папка ещё не была вручную настроена пользователем и есть пресет, сразу применяем
            if (HasPreset && string.IsNullOrWhiteSpace(profile.DestinationFolder))
            {
                profile.DestinationFolder = preset!.RecommendedPath!;
            }

            GameFolder = profile.DestinationFolder;
        }

        OnPropertyChanged(nameof(HasGame));
    }

    [RelayCommand]
    private void ApplyPresetPath()
    {
        if (!string.IsNullOrWhiteSpace(PresetRecommendedPath))
        {
            GameFolder = PresetRecommendedPath;
            StatusMessage = _services.Localization.Format("Settings_PresetApplied", PresetRecommendedPath);
            StatusRequested?.Invoke(StatusMessage);
        }
    }

    private void ApplyLanguageSelection(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        var normalized = string.Equals(value, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "ru";
        if (!string.Equals(_services.Localization.Language, normalized, StringComparison.OrdinalIgnoreCase))
        {
            _services.Localization.SetLanguage(normalized);
        }

        _services.Settings.Settings.Language = normalized;
        _services.Settings.Save();

        // Пересобираем только локализуемые подписи (языки не трогаем — см. BuildLanguages).
        RebuildOptions();
    }

    private void ApplyThemeSelection(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        var normalized = string.Equals(value, "light", StringComparison.OrdinalIgnoreCase) ? "light" : "dark";
        _services.Settings.Settings.SelectedTheme = normalized;
        _services.Settings.Save();
        ThemeService.Apply(normalized);
    }

    [RelayCommand]
    private void BrowseSteamCmd()
    {
        var dialog = new OpenFileDialog
        {
            Filter = "steamcmd.exe|steamcmd.exe|Все файлы|*.*",
            Title = _services.Localization.Get("Settings_SteamCmd")
        };

        if (dialog.ShowDialog() == true)
        {
            SteamCmdPath = dialog.FileName;
        }
    }

    [RelayCommand]
    private void BrowseGameFolder()
    {
        if (!HasGame)
        {
            StatusRequested?.Invoke(_services.Localization.Get("Settings_NeedGame"));
            return;
        }

        var dialog = new OpenFolderDialog
        {
            Title = _services.Localization.Get("Settings_GameFolder")
        };

        if (dialog.ShowDialog() == true)
        {
            var folder = dialog.FolderName;
            var preset = _services.Presets.GetPreset(_currentAppId);
            if (!string.IsNullOrWhiteSpace(preset?.ModsSubfolder))
            {
                var normSub = preset.ModsSubfolder.Trim('\\', '/');
                var normalizedFolder = folder.Replace('/', '\\').TrimEnd('\\');
                if (!normalizedFolder.EndsWith(normSub, StringComparison.OrdinalIgnoreCase))
                {
                    folder = Path.Combine(folder, preset.ModsSubfolder);
                }
            }
            GameFolder = folder;
        }
    }

    [RelayCommand]
    private void OpenModsRoot()
    {
        try
        {
            Directory.CreateDirectory(_services.Paths.DefaultModsRoot);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_services.Paths.DefaultModsRoot}\"")
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _services.Log.Warn("Не удалось открыть папку модов: " + ex.Message);
        }
    }

    [RelayCommand]
    private async Task CheckAppUpdateAsync()
    {
        IsCheckingUpdate = true;
        try
        {
            var info = await _services.Updates.CheckAppUpdateAsync().ConfigureAwait(true);
            UpdateUrl = info.Url;
            HasUpdate = info.HasUpdate;

            if (info.CheckDisabled)
            {
                StatusMessage = _services.Localization.Get("Settings_UpdateCheckDisabled");
            }
            else if (!string.IsNullOrWhiteSpace(info.Error))
            {
                StatusMessage = info.Error!;
            }
            else if (info.HasUpdate)
            {
                StatusMessage = _services.Localization.Format(
                    "Settings_UpdateAvailable", info.Version ?? string.Empty, info.Url ?? string.Empty);
            }
            else
            {
                StatusMessage = _services.Localization.Format("Settings_NoUpdates", CurrentVersion);
            }
        }
        catch (Exception ex)
        {
            UpdateUrl = null;
            HasUpdate = false;
            StatusMessage = _services.Localization.Format("Msg_SearchFailed", ex.Message);
        }
        finally
        {
            IsCheckingUpdate = false;
        }
    }

    [RelayCommand]
    private void OpenUpdateUrl()
    {
        if (string.IsNullOrWhiteSpace(UpdateUrl))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(UpdateUrl) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
        }
    }

    [RelayCommand]
    private void Save()
    {
        var settings = _services.Settings.Settings;
        settings.Language = SelectedLanguage;
        settings.SelectedTheme = SelectedTheme;
        settings.MaxParallelDownloads = Math.Clamp(MaxParallelDownloads, 1, 8);
        settings.MaxRetries = Math.Clamp(MaxRetries, 0, 10);
        settings.DownloadEngine = SelectedEngine;
        settings.AddDependenciesByDefault = AddDependenciesByDefault;
        settings.DefaultFolderNaming = SelectedFolderNaming;
        settings.DefaultMoveAfterDownload = MoveAfterDownload;
        settings.SteamCmdPath = string.IsNullOrWhiteSpace(SteamCmdPath) ? null : SteamCmdPath.Trim();
        settings.GitHubRepo = string.IsNullOrWhiteSpace(GitHubRepo) ? string.Empty : GitHubRepo.Trim();

        if (_currentAppId != 0)
        {
            var profile = _services.Settings.GetOrCreateProfile(_currentAppId, CurrentGameName);
            if (!string.IsNullOrWhiteSpace(GameFolder))
            {
                profile.DestinationFolder = GameFolder.Trim();
            }

            profile.FolderNaming = SelectedFolderNaming;
            profile.MoveAfterDownload = MoveAfterDownload;
        }

        _services.Settings.Save();

        // Пересобирать списки настроек нужно только при реальной смене языка:
        // иначе каждое сохранение сбрасывало выбранные значения в выпадающих списках.
        if (!string.Equals(_services.Localization.Language, SelectedLanguage, StringComparison.OrdinalIgnoreCase))
        {
            _services.Localization.SetLanguage(SelectedLanguage);
        }

        ThemeService.Apply(SelectedTheme);
        StatusMessage = _services.Localization.Get("Settings_Saved");
        LanguageChanged?.Invoke();
        StatusRequested?.Invoke(StatusMessage);
    }

    public void RefreshTexts()
    {
        var settings = _services.Settings.Settings;

        // Пересборка списков создаёт новые объекты элементов; чтобы ComboBox
        // не «отлип» от выбранного значения, восстанавливаем выбор явно.
        SelectedTheme = string.Equals(settings.SelectedTheme, "light", StringComparison.OrdinalIgnoreCase) ? "light" : "dark";
        SelectedLanguage = string.Equals(settings.Language, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "ru";
        SelectedEngine = settings.DownloadEngine;
        SelectedFolderNaming = settings.DefaultFolderNaming;

        RebuildOptions();
        CurrentVersion = _services.Updates.CurrentVersion;
        OnPropertyChanged(nameof(VersionText));
    }

    partial void OnCurrentVersionChanged(string value)
    {
        OnPropertyChanged(nameof(VersionText));
    }

    private void RebuildOptions()
    {
        // Обновляем только подписи: сами списки не пересоздаются, поэтому
        // ComboBox сохраняет выбранный элемент.
        Themes[0].Label = _services.Localization.Get("Theme_Dark");
        Themes[1].Label = _services.Localization.Get("Theme_Light");

        Engines[0].Label = _services.Localization.Get("Engine_Auto");
        Engines[1].Label = _services.Localization.Get("Engine_SteamKit");
        Engines[2].Label = _services.Localization.Get("Engine_SteamCmd");
        Engines[3].Label = _services.Localization.Get("Engine_DirectUrl");

        FolderNamings[0].Label = _services.Localization.Get("Folder_Title");
        FolderNamings[1].Label = _services.Localization.Get("Folder_ModId");

        OnPropertyChanged(nameof(SelectedTheme));
        OnPropertyChanged(nameof(SelectedLanguage));
        OnPropertyChanged(nameof(SelectedEngine));
        OnPropertyChanged(nameof(SelectedFolderNaming));
    }
}
