using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SteamWorkshopBrowser.Helpers;
using SteamWorkshopBrowser.Models;
using SteamWorkshopBrowser.Services;

namespace SteamWorkshopBrowser.ViewModels;

public sealed partial class CartViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly CartService _cart;

    public CartViewModel(AppServices services)
    {
        _services = services;
        _cart = services.Cart;
        _cart.Changed += OnCartChanged;
        _includeDependencies = services.Settings.Settings.AddDependenciesByDefault;
    }

    public ObservableCollection<CartItem> Items => _cart.Items;

    [ObservableProperty]
    private bool _includeDependencies;

    [ObservableProperty]
    private string _currentGameName = string.Empty;

    public bool IsEmpty => Items.Count == 0;
    public bool HasItems => Items.Count > 0;
    public string CountText => _services.Localization.FormatPlural("Cart_Count", Items.Count);
    public string TotalText => _services.Localization.Format("Cart_Total", FileSystemHelpers.FormatBytes(_cart.TotalSize));
    public bool CanDownload => Items.Count > 0;

    public event Action<string>? StatusMessage;
    public event Action? DownloadsRequested;

    public void RefreshTexts()
    {
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(TotalText));
    }

    partial void OnIncludeDependenciesChanged(bool value)
    {
        _services.Settings.Settings.AddDependenciesByDefault = value;
        _services.Settings.Save();
    }

    [RelayCommand]
    private void Remove(CartItem? item)
    {
        if (item is not null)
        {
            _cart.Remove(item.Id);
        }
    }

    [RelayCommand]
    private void Clear()
    {
        _cart.Clear();
    }

    [RelayCommand]
    private async Task DownloadAllAsync()
    {
        await EnqueueAsync(Items).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task DownloadItemAsync(CartItem? item)
    {
        if (item is not null)
        {
            await EnqueueAsync(new[] { item }).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private void ExportList()
    {
        if (Items.Count == 0)
        {
            StatusMessage?.Invoke(_services.Localization.Get("Msg_NoItems"));
            return;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = _services.Localization.Get("Cart_ExportTitle"),
            Filter = _services.Localization.Get("Cart_ExportFilter"),
            FileName = $"workshop-list-{DateTime.Now:yyyyMMdd-HHmm}.txt"
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            var lines = Items.Select(x =>
                $"https://steamcommunity.com/sharedfiles/filedetails/?id={x.Id}\t{x.Title}\t{x.GameName}");
            File.WriteAllLines(dialog.FileName, lines);
            StatusMessage?.Invoke(_services.Localization.Format("Cart_ExportSaved", dialog.FileName));
        }
        catch (Exception ex)
        {
            StatusMessage?.Invoke(_services.Localization.Format("Cart_ExportFailed", ex.Message));
        }
    }

    private async Task EnqueueAsync(IEnumerable<CartItem> items)
    {
        var list = items.Where(x => x.IsAvailable).ToList();
        if (list.Count == 0)
        {
            StatusMessage?.Invoke(_services.Localization.Get("Msg_NoItems"));
            return;
        }

        var details = list.Select(ToDetails).ToList();
        var count = await _services.Orchestrator
            .EnqueueAsync(details, ResolveGameName(list))
            .ConfigureAwait(true);

        StatusMessage?.Invoke(_services.Localization.Format(count > 0 ? "Msg_Enqueued" : "Msg_AlreadyQueued", count));
        if (count > 0)
        {
            DownloadsRequested?.Invoke();
        }
    }

    private string ResolveGameName(IEnumerable<CartItem> items)
    {
        var names = items.Select(x => x.GameName).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToArray();
        return names.Length == 1 ? names[0] : CurrentGameName;
    }

    private static ModDetails ToDetails(CartItem item) => new()
    {
        Id = item.Id,
        AppId = item.AppId,
        Title = item.Title,
        PreviewUrl = item.PreviewUrl,
        FileSize = item.FileSize,
        FileUrl = item.FileUrl,
        ManifestId = item.ManifestId,
        FileName = item.FileName,
        Result = item.IsAvailable ? 1 : 9,
        IsCollection = item.IsCollection
    };

    private void OnCartChanged()
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(TotalText));
        OnPropertyChanged(nameof(CanDownload));
    }
}
