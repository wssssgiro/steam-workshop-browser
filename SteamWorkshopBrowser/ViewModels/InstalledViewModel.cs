using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SteamWorkshopBrowser.Helpers;
using SteamWorkshopBrowser.Models;
using SteamWorkshopBrowser.Services;

namespace SteamWorkshopBrowser.ViewModels;

public sealed partial class InstalledViewModel : ObservableObject
{
    private readonly AppServices _services;
    private uint _currentAppId;
    private string _currentGameName = string.Empty;
    private string _destinationFolder = string.Empty;

    public InstalledViewModel(AppServices services)
    {
        _services = services;
    }

    public ObservableCollection<InstalledModItem> Items { get; } = new();
    public ObservableCollection<InstalledModItem> FilteredItems { get; } = new();

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private bool _isEmpty = true;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private string _totalCountText = string.Empty;

    [ObservableProperty]
    private string _totalSizeText = string.Empty;

    [ObservableProperty]
    private string _gameFolder = string.Empty;

    public bool HasGame => _currentAppId != 0;

    public event Action<string>? OpenWorkshopRequested;

    public void SetGame(uint appId, string gameName)
    {
        _currentAppId = appId;
        _currentGameName = gameName;
        OnPropertyChanged(nameof(HasGame));

        if (appId != 0)
        {
            var profile = _services.Settings.GetOrCreateProfile(appId, gameName);
            _destinationFolder = profile.DestinationFolder;
            GameFolder = _destinationFolder;
            ScanCommand.Execute(null);
        }
        else
        {
            _destinationFolder = string.Empty;
            GameFolder = string.Empty;
            Items.Clear();
            FilteredItems.Clear();
            IsEmpty = true;
            TotalCountText = string.Empty;
            TotalSizeText = string.Empty;
        }
    }

    public void RefreshTexts()
    {
        UpdateStats();
    }

    partial void OnSearchTextChanged(string value)
    {
        ApplyFilter();
    }

    [RelayCommand]
    private async Task ScanAsync()
    {
        if (string.IsNullOrWhiteSpace(_destinationFolder) || !Directory.Exists(_destinationFolder))
        {
            Items.Clear();
            FilteredItems.Clear();
            IsEmpty = true;
            TotalCountText = string.Empty;
            TotalSizeText = string.Empty;
            StatusMessage = _services.Localization.Get("Installed_NotFound");
            return;
        }

        IsLoading = true;
        StatusMessage = _services.Localization.Get("Installed_Scanning");

        try
        {
            var targetFolder = _destinationFolder;
            var appId = _currentAppId;
            var scanned = await Task.Run(() => InstalledModsScanner.Scan(targetFolder, appId, _services.History))
                .ConfigureAwait(true);

            Items.Clear();
            foreach (var item in scanned)
            {
                Items.Add(item);
            }

            ApplyFilter();
            StatusMessage = string.Empty;
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
            _services.Log.Error("Ошибка сканирования установленных модов", ex);
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void ApplyFilter()
    {
        FilteredItems.Clear();
        var query = SearchText?.Trim();

        IEnumerable<InstalledModItem> matches = Items;
        if (!string.IsNullOrWhiteSpace(query))
        {
            matches = Items.Where(x =>
                x.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                x.FolderName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                x.Author.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (x.Id > 0 && x.Id.ToString().Contains(query, StringComparison.OrdinalIgnoreCase)));
        }

        foreach (var item in matches)
        {
            FilteredItems.Add(item);
        }

        IsEmpty = FilteredItems.Count == 0;
        UpdateStats();
    }

    private void UpdateStats()
    {
        var count = Items.Count;
        var totalBytes = Items.Sum(x => x.Size);

        TotalCountText = _services.Localization.Format("Installed_Count", count);
        TotalSizeText = _services.Localization.Format("Installed_TotalSize", FileSystemHelpers.FormatBytes(totalBytes));
    }

    [RelayCommand]
    private void OpenFolder(InstalledModItem? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.FullPath) || !Directory.Exists(item.FullPath))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{item.FullPath}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _services.Log.Warn("Не удалось открыть папку мода: " + ex.Message);
        }
    }

    [RelayCommand]
    private void OpenGameFolder()
    {
        if (string.IsNullOrWhiteSpace(GameFolder) || !Directory.Exists(GameFolder))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{GameFolder}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _services.Log.Warn("Не удалось открыть папку игры: " + ex.Message);
        }
    }

    [RelayCommand]
    private void OpenInWorkshop(InstalledModItem? item)
    {
        if (item is null || !item.HasWorkshopId)
        {
            return;
        }

        OpenWorkshopRequested?.Invoke(item.WorkshopUrl);
    }

    [RelayCommand]
    private void Delete(InstalledModItem? item)
    {
        if (item is null)
        {
            return;
        }

        var confirmTitle = _services.Localization.Get("Installed_DeleteTitle");
        var confirmMsg = _services.Localization.Format("Installed_DeleteConfirm", item.Title);

        var result = MessageBox.Show(confirmMsg, confirmTitle, MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            if (Directory.Exists(item.FullPath))
            {
                Directory.Delete(item.FullPath, recursive: true);
            }

            if (item.Id > 0)
            {
                _services.History.Remove(item.Id);
            }

            // Для игр Paradox удаляем также внешний файл дескриптора .mod
            var parentDir = Path.GetDirectoryName(item.FullPath);
            if (!string.IsNullOrWhiteSpace(parentDir))
            {
                var descriptorPath = Path.Combine(parentDir, $"{item.FolderName}.mod");
                if (File.Exists(descriptorPath))
                {
                    try { File.Delete(descriptorPath); } catch { /* ignore */ }
                }
            }

            Items.Remove(item);
            FilteredItems.Remove(item);
            IsEmpty = FilteredItems.Count == 0;
            UpdateStats();

            _services.Log.Info($"Удален мод {item.Title} ({item.FullPath})");
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, confirmTitle, MessageBoxButton.OK, MessageBoxImage.Error);
            _services.Log.Error($"Ошибка удаления мода {item.FullPath}", ex);
        }
    }
}
