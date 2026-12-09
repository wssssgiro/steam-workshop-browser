using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using SteamWorkshopBrowser.Models;

namespace SteamWorkshopBrowser.Services;

public sealed class CartService : ObservableObject
{
    private readonly DependencyResolver _resolver;
    private readonly SteamApiClient _api;
    private readonly ImageCache _images;
    private readonly HistoryService _history;
    private readonly LogService _log;
    private readonly System.Windows.Threading.Dispatcher _dispatcher;

    public CartService(
        DependencyResolver resolver,
        SteamApiClient api,
        ImageCache images,
        HistoryService history,
        LogService log)
    {
        _resolver = resolver;
        _api = api;
        _images = images;
        _history = history;
        _log = log;
        _dispatcher = Application.Current.Dispatcher;
    }

    public ObservableCollection<CartItem> Items { get; } = new();

    public int Count => Items.Count;

    public long TotalSize => Items.Sum(x => x.FileSize);

    public bool Contains(ulong id) => Items.Any(x => x.Id == id);

    public event Action? Changed;

    public IReadOnlyList<CartItem> Snapshot() => Items.ToArray();

    public async Task<CartAddOutcome> AddModAsync(
        ulong id,
        uint? pageAppId,
        bool includeDependencies,
        IReadOnlyList<ulong>? pageRequiredItems = null,
        string gameName = "",
        CancellationToken cancellationToken = default)
    {
        var roots = new List<ulong> { id };
        if (pageRequiredItems is not null)
        {
            roots.AddRange(pageRequiredItems.Where(x => x > 0 && x != id));
        }

        var resolution = await _resolver.ResolveAsync(
            roots.Distinct().ToArray(),
            pageAppId,
            expandCollections: true,
            includeRequiredItems: includeDependencies,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return await AddResolutionAsync(resolution, gameName, cancellationToken).ConfigureAwait(false);
    }

    public async Task<CartAddOutcome> AddCollectionAsync(
        ulong collectionId,
        uint? pageAppId,
        string gameName = "",
        CancellationToken cancellationToken = default)
    {
        var resolution = await _resolver.ResolveAsync(
            new[] { collectionId },
            pageAppId,
            expandCollections: true,
            includeRequiredItems: true,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return await AddResolutionAsync(resolution, gameName, cancellationToken).ConfigureAwait(false);
    }

    public async Task<CartAddOutcome> AddBatchAsync(
        IReadOnlyCollection<ulong> ids,
        uint? fallbackAppId,
        bool includeDependencies,
        string gameName = "",
        CancellationToken cancellationToken = default)
    {
        var resolution = await _resolver.ResolveAsync(
            ids,
            fallbackAppId,
            expandCollections: true,
            includeRequiredItems: includeDependencies,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return await AddResolutionAsync(resolution, gameName, cancellationToken).ConfigureAwait(false);
    }

    public async Task<CartAddOutcome> AddDetailsAsync(
        IEnumerable<ModDetails> details,
        string gameName = "",
        CancellationToken cancellationToken = default)
    {
        var resolution = new DependencyResolutionResult();
        resolution.Items.AddRange(details.Where(x => x.Id > 0));
        return await AddResolutionAsync(resolution, gameName, cancellationToken).ConfigureAwait(false);
    }

    private async Task<CartAddOutcome> AddResolutionAsync(
        DependencyResolutionResult resolution,
        string gameName,
        CancellationToken cancellationToken)
    {
        var added = new List<CartItem>();
        var skipped = 0;
        var failed = 0;

        await _dispatcher.InvokeAsync(() =>
        {
            foreach (var details in resolution.Items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (details.IsCollection)
                {
                    continue;
                }

                if (!details.IsAvailable)
                {
                    failed++;
                    continue;
                }

                if (Items.Any(x => x.Id == details.Id))
                {
                    skipped++;
                    continue;
                }

                var item = CartItem.FromDetails(details, gameName);
                var existing = _history.Find(details.Id);
                if (existing is not null && !string.IsNullOrWhiteSpace(existing.DestinationPath) && Directory.Exists(existing.DestinationPath))
                {
                    item.IsAlreadyInstalled = true;
                }

                Items.Add(item);
                added.Add(item);
            }

            NotifyChanged();
        });

        foreach (var item in added)
        {
            _ = LoadImageAsync(item, cancellationToken);
        }

        if (added.Count > 0 || failed > 0)
        {
            _log.Info($"В корзину добавлено {added.Count} модов, пропущено {skipped}, ошибок {failed}.");
        }

        return new CartAddOutcome
        {
            AddedCount = added.Count,
            SkippedCount = skipped,
            FailedCount = failed,
            Warnings = resolution.Warnings,
            AddedItems = added
        };
    }

    private async Task LoadImageAsync(CartItem item, CancellationToken cancellationToken)
    {
        try
        {
            var image = await _images.GetAsync(item.PreviewUrl).ConfigureAwait(false);
            if (image is not null && !cancellationToken.IsCancellationRequested)
            {
                await _dispatcher.InvokeAsync(() => item.PreviewImage = image);
            }
        }
        catch
        {
            // Превью не критично.
        }
    }

    public void Remove(ulong id)
    {
        _dispatcher.Invoke(() =>
        {
            var item = Items.FirstOrDefault(x => x.Id == id);
            if (item is not null)
            {
                Items.Remove(item);
                NotifyChanged();
            }
        });
    }

    public void RemoveMany(IEnumerable<ulong> ids)
    {
        _dispatcher.Invoke(() =>
        {
            var set = ids.ToHashSet();
            for (var i = Items.Count - 1; i >= 0; i--)
            {
                if (set.Contains(Items[i].Id))
                {
                    Items.RemoveAt(i);
                }
            }

            NotifyChanged();
        });
    }

    public void Clear()
    {
        _dispatcher.Invoke(() =>
        {
            Items.Clear();
            NotifyChanged();
        });
    }

    public async Task<ModDetails?> GetDetailsAsync(ulong id, CancellationToken cancellationToken = default)
        => await _api.GetPublishedFileDetailsAsync(id, cancellationToken).ConfigureAwait(false);

    private void NotifyChanged()
    {
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(TotalSize));
        Changed?.Invoke();
    }
}
