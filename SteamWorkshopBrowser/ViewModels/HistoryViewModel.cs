using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SteamWorkshopBrowser.Helpers;
using SteamWorkshopBrowser.Models;
using SteamWorkshopBrowser.Services;

namespace SteamWorkshopBrowser.ViewModels;

public sealed partial class HistoryViewModel : ObservableObject
{
    private readonly AppServices _services;

    public HistoryViewModel(AppServices services)
    {
        _services = services;
        Reload();
        _services.Orchestrator.StateChanged += OnDownloadsChanged;
    }

    public ObservableCollection<HistoryEntry> Items { get; } = new();
    public ObservableCollection<UpdateCandidate> Updates { get; } = new();

    [ObservableProperty]
    private bool _isCheckingUpdates;

    [ObservableProperty]
    private bool _hasUpdates;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    public bool IsEmpty => Items.Count == 0;

    public string UpdateCountText => _services.Localization.Format("History_UpdatesFound", Updates.Count);

    public event Action? DownloadsRequested;

    [RelayCommand]
    private void Reload()
    {
        Items.Clear();
        foreach (var entry in _services.History.All.OrderByDescending(x => x.DownloadedAtUtc))
        {
            Items.Add(entry);
        }

        OnPropertyChanged(nameof(IsEmpty));
    }

    [RelayCommand]
    private async Task CheckUpdatesAsync()
    {
        if (Items.Count == 0)
        {
            StatusMessage = _services.Localization.Get("History_Empty");
            return;
        }

        IsCheckingUpdates = true;
        StatusMessage = _services.Localization.Get("History_Checking");
        try
        {
            var result = await _services.Updates
                .CheckModUpdatesAsync(Items.ToArray())
                .ConfigureAwait(true);

            Updates.Clear();
            foreach (var update in result.Updates)
            {
                Updates.Add(update);
            }

            HasUpdates = Updates.Count > 0;
            OnPropertyChanged(nameof(UpdateCountText));
            StatusMessage = result.Warnings.Count > 0
                ? string.Join(" ", result.Warnings)
                : HasUpdates
                    ? UpdateCountText
                    : _services.Localization.Get("History_NoUpdates");
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
        }
        finally
        {
            IsCheckingUpdates = false;
        }
    }

    [RelayCommand]
    private async Task DownloadUpdatesAsync()
    {
        if (Updates.Count == 0)
        {
            return;
        }

        var details = Updates.Select(x => x.Latest).ToList();
        var count = await _services.Orchestrator
            .EnqueueAsync(details, string.Empty, force: true)
            .ConfigureAwait(true);

        StatusMessage = _services.Localization.Format("Msg_Enqueued", count);
        if (count > 0)
        {
            DownloadsRequested?.Invoke();
        }
    }

    [RelayCommand]
    private async Task RedownloadAsync(HistoryEntry? entry)
    {
        if (entry is null)
        {
            return;
        }

        try
        {
            var details = await _services.Api.GetPublishedFileDetailsAsync(entry.PublishedFileId).ConfigureAwait(true);
            if (details is null || !details.IsAvailable)
            {
                StatusMessage = _services.Localization.Get("History_Unavailable");
                return;
            }

            var count = await _services.Orchestrator
                .EnqueueAsync(new[] { details }, _services.Settings.GetOrCreateProfile(entry.AppId, string.Empty).GameName, force: true)
                .ConfigureAwait(true);
            StatusMessage = _services.Localization.Format("Msg_Enqueued", count);
            if (count > 0)
            {
                DownloadsRequested?.Invoke();
            }
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
        }
    }

    [RelayCommand]
    private void OpenFolder(HistoryEntry? entry)
    {
        if (entry is null || string.IsNullOrWhiteSpace(entry.DestinationPath))
        {
            return;
        }

        try
        {
            var path = entry.DestinationPath;
            if (!Directory.Exists(path))
            {
                path = Path.GetDirectoryName(path) ?? string.Empty;
            }

            if (Directory.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            StatusMessage = _services.Localization.Format("Msg_OpenFolderFailed", ex.Message);
        }
    }

    [RelayCommand]
    private void DeleteFiles(HistoryEntry? entry)
    {
        if (entry is null)
        {
            return;
        }

        var confirm = System.Windows.MessageBox.Show(
            _services.Localization.Format("History_DeleteFilesConfirm", entry.Title),
            _services.Localization.Get("History_DeleteFilesTitle"),
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning);

        if (confirm != System.Windows.MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            if (!string.IsNullOrWhiteSpace(entry.DestinationPath) && Directory.Exists(entry.DestinationPath))
            {
                Directory.Delete(entry.DestinationPath, true);
            }

            if (!string.IsNullOrWhiteSpace(entry.DestinationPath))
            {
                var folderName = Path.GetFileName(entry.DestinationPath);
                var parent = Path.GetDirectoryName(entry.DestinationPath);
                if (!string.IsNullOrWhiteSpace(parent))
                {
                    var descriptor = Path.Combine(parent, $"{folderName}.mod");
                    if (File.Exists(descriptor))
                    {
                        File.Delete(descriptor);
                    }
                }
            }

            _services.History.Remove(entry.PublishedFileId);
            Items.Remove(entry);
            OnPropertyChanged(nameof(IsEmpty));
            StatusMessage = _services.Localization.Format("History_DeletedSuccess", entry.Title);
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
        }
    }

    [RelayCommand]
    private void Clear()
    {
        if (Items.Count == 0)
        {
            return;
        }

        var confirm = System.Windows.MessageBox.Show(
            _services.Localization.Get("History_ClearConfirm"),
            _services.Localization.Get("History_Clear"),
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Question);
        if (confirm != System.Windows.MessageBoxResult.Yes)
        {
            return;
        }

        _services.History.Clear();
        Updates.Clear();
        HasUpdates = false;
        Reload();
        StatusMessage = _services.Localization.Get("History_Cleared");
    }

    private void OnDownloadsChanged()
    {
        if (Items.Count != _services.History.All.Count)
        {
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(Reload);
        }
    }

    public void RefreshTexts()
    {
        OnPropertyChanged(nameof(UpdateCountText));
    }

    public static string SizeText(HistoryEntry entry) => FileSystemHelpers.FormatBytes(entry.FileSize);

    public static string DateText(HistoryEntry entry)
        => entry.DownloadedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
}
