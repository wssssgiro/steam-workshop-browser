using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SteamWorkshopBrowser.Models;
using SteamWorkshopBrowser.Services;

namespace SteamWorkshopBrowser.ViewModels;

public sealed partial class BatchImportViewModel : ObservableObject
{
    private static readonly Regex IdRegex = new(
        @"(?:filedetails/\?id=|\bid=)?(\b\d{6,12}\b)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly AppServices _services;
    private readonly uint _currentAppId;
    private readonly string _currentGameName;

    public BatchImportViewModel(AppServices services, uint currentAppId, string currentGameName)
    {
        _services = services;
        _currentAppId = currentAppId;
        _currentGameName = currentGameName;
        _includeDependencies = services.Settings.Settings.AddDependenciesByDefault;
        UpdateParsedCount();
    }

    [ObservableProperty]
    private string _inputText = string.Empty;

    [ObservableProperty]
    private int _foundCount;

    [ObservableProperty]
    private bool _includeDependencies = true;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _statusText = string.Empty;

    public event Action<bool>? RequestClose;
    public event Action? NavigateToDownloadsRequested;

    public List<ulong> ParsedIds { get; private set; } = new();

    partial void OnInputTextChanged(string value)
    {
        UpdateParsedCount();
    }

    private void UpdateParsedCount()
    {
        if (string.IsNullOrWhiteSpace(InputText))
        {
            ParsedIds = new List<ulong>();
            FoundCount = 0;
            StatusText = string.Empty;
            return;
        }

        var matches = IdRegex.Matches(InputText);
        var set = new HashSet<ulong>();
        var list = new List<ulong>();

        foreach (Match match in matches)
        {
            if (ulong.TryParse(match.Groups[1].Value, out var id) && id > 0)
            {
                if (set.Add(id))
                {
                    list.Add(id);
                }
            }
        }

        ParsedIds = list;
        FoundCount = list.Count;
        StatusText = _services.Localization.Format("Batch_FoundCount", FoundCount);
    }

    [RelayCommand]
    private async Task AddToCartAsync()
    {
        if (ParsedIds.Count == 0 || IsBusy)
        {
            return;
        }

        IsBusy = true;
        StatusText = _services.Localization.Get("Batch_Resolving");

        try
        {
            var outcome = await _services.Cart.AddBatchAsync(
                ParsedIds,
                _currentAppId == 0 ? null : _currentAppId,
                IncludeDependencies,
                _currentGameName).ConfigureAwait(true);

            var msg = _services.Localization.Format(
                "Msg_CartAdded", outcome.AddedCount, outcome.SkippedCount, outcome.FailedCount);
            RequestClose?.Invoke(true);
        }
        catch (Exception ex)
        {
            StatusText = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task DownloadNowAsync()
    {
        if (ParsedIds.Count == 0 || IsBusy)
        {
            return;
        }

        IsBusy = true;
        StatusText = _services.Localization.Get("Batch_Resolving");

        try
        {
            var resolution = await _services.Resolver.ResolveAsync(
                ParsedIds,
                _currentAppId == 0 ? null : _currentAppId,
                expandCollections: true,
                includeRequiredItems: IncludeDependencies).ConfigureAwait(true);

            var validMods = resolution.Items.Where(x => !x.IsCollection && x.IsAvailable).ToList();
            if (validMods.Count > 0)
            {
                await _services.Orchestrator.EnqueueAsync(validMods, _currentGameName).ConfigureAwait(true);
            }

            NavigateToDownloadsRequested?.Invoke();
            RequestClose?.Invoke(true);
        }
        catch (Exception ex)
        {
            StatusText = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Close()
    {
        RequestClose?.Invoke(false);
    }
}
