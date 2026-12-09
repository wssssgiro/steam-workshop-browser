using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SteamWorkshopBrowser.Models;
using SteamWorkshopBrowser.Services;

namespace SteamWorkshopBrowser.ViewModels;

public sealed partial class DownloadsViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly DownloadOrchestrator _orchestrator;

    public DownloadsViewModel(AppServices services)
    {
        _services = services;
        _orchestrator = services.Orchestrator;
        _orchestrator.StateChanged += OnStateChanged;
        _orchestrator.PropertyChanged += (_, _) => RaiseAggregate();
    }

    public ObservableCollection<DownloadJobItem> Items => _orchestrator.Items;

    public double OverallProgress => _orchestrator.OverallProgress;
    public int ActiveCount => _orchestrator.ActiveCount;
    public int QueuedCount => _orchestrator.QueuedCount;
    public bool HasActive => _orchestrator.HasActive;
    public bool IsPaused => _orchestrator.IsPaused;
    public int CompletedCount => _orchestrator.CompletedCount;
    public int WaitingForLoginCount => _orchestrator.WaitingForLoginCount;

    public bool IsEmpty => Items.Count == 0;
    public bool HasItems => Items.Count > 0;
    public bool HasWaitingForLogin => Items.Any(x => x.IsBlockedByValve);

    public string Summary => _services.Localization.Format("Downloads_Summary", ActiveCount, QueuedCount, CompletedCount);

    [RelayCommand]
    private void PauseAll() => _orchestrator.Pause();

    [RelayCommand]
    private void ResumeAll() => _orchestrator.Resume();

    [RelayCommand]
    private void CancelAll() => _orchestrator.CancelAll();

    [RelayCommand]
    private void ClearFinished() => _orchestrator.ClearFinished();

    [RelayCommand]
    private void RetryLogin() => _orchestrator.RetryWaitingForLogin();

    [RelayCommand]
    private void PauseItem(DownloadJobItem? item)
    {
        if (item is not null)
        {
            _orchestrator.PauseItem(item);
        }
    }

    [RelayCommand]
    private void ResumeItem(DownloadJobItem? item)
    {
        if (item is not null)
        {
            _orchestrator.ResumeItem(item);
        }
    }

    [RelayCommand]
    private void CancelItem(DownloadJobItem? item)
    {
        if (item is not null)
        {
            _orchestrator.Cancel(item);
        }
    }

    public event Action<DownloadJobItem>? FindMirrorRequested;

    [RelayCommand]
    private void FindMirror(DownloadJobItem? item)
    {
        if (item is not null)
        {
            FindMirrorRequested?.Invoke(item);
        }
    }

    [RelayCommand]
    private void RetryItem(DownloadJobItem? item)
    {
        if (item is not null)
        {
            _orchestrator.Retry(item);
        }
    }

    [RelayCommand]
    private void OpenFolder(DownloadJobItem? item)
    {
        if (item is null)
        {
            return;
        }

        var path = item.DestinationPath;
        if (!Directory.Exists(path))
        {
            path = Path.GetDirectoryName(path);
        }

        try
        {
            if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            _services.Log.Warn("Не удалось открыть папку: " + ex.Message);
        }
    }

    public void RefreshTexts()
    {
        _orchestrator.RefreshLocalizedTexts();
        RaiseAggregate();
    }

    private void OnStateChanged()
    {
        RaiseAggregate();
    }

    private void RaiseAggregate()
    {
        OnPropertyChanged(nameof(OverallProgress));
        OnPropertyChanged(nameof(ActiveCount));
        OnPropertyChanged(nameof(QueuedCount));
        OnPropertyChanged(nameof(HasActive));
        OnPropertyChanged(nameof(IsPaused));
        OnPropertyChanged(nameof(CompletedCount));
        OnPropertyChanged(nameof(WaitingForLoginCount));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(HasWaitingForLogin));
        OnPropertyChanged(nameof(Summary));
    }
}
