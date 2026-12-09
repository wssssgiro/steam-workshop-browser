using SteamWorkshopBrowser.Models;

namespace SteamWorkshopBrowser.Services;

public sealed class DependencyResolutionResult
{
    public List<ModDetails> Items { get; } = new();
    public List<string> Warnings { get; } = new();
    public bool LimitReached { get; set; }
}

public sealed class DependencyResolver
{
    private readonly SteamApiClient _api;
    private readonly LogService _log;

    public DependencyResolver(SteamApiClient api, LogService log)
    {
        _api = api;
        _log = log;
    }

    /// <summary>
    /// Рекурсивно раскрывает коллекции и Required items. Возвращает элементы в порядке:
    /// сначала корень, затем коллекции/зависимости по уровням. Дубликаты исключены.
    /// </summary>
    public async Task<DependencyResolutionResult> ResolveAsync(
        IReadOnlyCollection<ulong> rootIds,
        uint? fallbackAppId,
        bool expandCollections,
        bool includeRequiredItems,
        int maxItems = 2000,
        CancellationToken cancellationToken = default)
    {
        var result = new DependencyResolutionResult();
        var visited = new HashSet<ulong>();
        var frontier = new List<ulong>();
        foreach (var id in rootIds.Where(x => x > 0).Distinct())
        {
            if (visited.Add(id))
            {
                frontier.Add(id);
            }
        }

        var depth = 0;
        const int maxDepth = 10;
        while (frontier.Count > 0 && depth < maxDepth && !cancellationToken.IsCancellationRequested)
        {
            depth++;
            IReadOnlyList<ModDetails> details;
            try
            {
                details = await _api.GetPublishedFileDetailsAsync(frontier, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                result.Warnings.Add($"Не удалось получить данные модов: {ex.Message}");
                break;
            }

            var byId = details.ToDictionary(x => x.Id);
            foreach (var id in frontier)
            {
                if (!byId.TryGetValue(id, out var item))
                {
                    result.Warnings.Add($"Мод {id} не найден или недоступен.");
                    continue;
                }

                if (item.AppId == 0 && fallbackAppId.HasValue)
                {
                    item.AppId = fallbackAppId.Value;
                }

                if (!item.IsAvailable)
                {
                    result.Warnings.Add($"Мод {id} недоступен: {DescribeUnavailable(item)}");
                    continue;
                }

                if (result.Items.Any(x => x.Id == id))
                {
                    continue;
                }

                result.Items.Add(item);
                if (result.Items.Count >= maxItems)
                {
                    result.LimitReached = true;
                    result.Warnings.Add($"Достигнут лимит в {maxItems} модов. Остальные зависимости не добавлены.");
                    return result;
                }
            }

            var known = result.Items.Where(x => frontier.Contains(x.Id)).ToList();

            // Коллекции определяем пачкой: GetPublishedFileDetails не сообщает file_type.
            if (expandCollections && known.Count > 0)
            {
                try
                {
                    var collectionMap = await _api.GetCollectionDetailsAsync(known.Select(x => x.Id), cancellationToken)
                        .ConfigureAwait(false);
                    foreach (var item in known)
                    {
                        if (collectionMap.TryGetValue(item.Id, out var collection) && collection.IsCollection)
                        {
                            item.IsCollection = true;
                            item.CollectionChildren = collection.Children;
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    result.Warnings.Add($"Не удалось раскрыть коллекции: {ex.Message}");
                }
            }

            var next = new List<ulong>();
            foreach (var item in known)
            {
                if (item.IsCollection && expandCollections)
                {
                    foreach (var childId in item.CollectionChildren)
                    {
                        if (visited.Add(childId))
                        {
                            next.Add(childId);
                        }
                    }
                }
            }

            if (includeRequiredItems)
            {
                var requiredTasks = known
                    .Where(x => !x.IsCollection && x.RequiredItems.Count == 0)
                    .Select(async item =>
                    {
                        var required = await _api.GetRequiredItemsAsync(item.Id, cancellationToken).ConfigureAwait(false);
                        return (item, required);
                    })
                    .ToList();

                if (requiredTasks.Count > 0)
                {
                    var all = await Task.WhenAll(requiredTasks).ConfigureAwait(false);
                    foreach (var (item, required) in all)
                    {
                        item.RequiredItems = required.ToList();
                        foreach (var requiredId in required)
                        {
                            if (visited.Add(requiredId))
                            {
                                next.Add(requiredId);
                            }
                        }
                    }
                }
            }

            frontier = next;
            cancellationToken.ThrowIfCancellationRequested();
        }

        if (depth >= maxDepth)
        {
            result.Warnings.Add("Достигнута максимальная глубина зависимостей (10).");
        }

        _log.Info($"Разбор зависимостей: получено {result.Items.Count} модов, предупреждений {result.Warnings.Count}.");
        return result;
    }

    private static string DescribeUnavailable(ModDetails details)
    {
        if (details.Banned)
        {
            return "забанен или скрыт модерацией";
        }

        if (details.Visibility != 0)
        {
            return "приватный";
        }

        return details.Result switch
        {
            9 => "удалён или приватный",
            15 => "доступ запрещён",
            _ => $"код Steam {details.Result}"
        };
    }
}
