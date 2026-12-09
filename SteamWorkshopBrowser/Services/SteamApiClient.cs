using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SteamWorkshopBrowser.Models;

namespace SteamWorkshopBrowser.Services;

public sealed class SteamApiException : Exception
{
    public SteamApiException(string message, Exception? inner = null) : base(message, inner)
    {
    }
}

public sealed class CollectionInfo
{
    public ulong Id { get; init; }
    public bool IsCollection { get; init; }
    public List<ulong> Children { get; init; } = new();
    public int Result { get; init; }
}

/// <summary>
/// Публичные Web API Steam. Ключ не требуется.
/// </summary>
public sealed class SteamApiClient : IDisposable
{
    private const string DetailsUrl = "https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/";
    private const string CollectionUrl = "https://api.steampowered.com/ISteamRemoteStorage/GetCollectionDetails/v1/";
    private const string StoreSearchUrl = "https://store.steampowered.com/api/storesearch/";
    private const string AppDetailsUrl = "https://store.steampowered.com/api/appdetails";
    private const int MaxBatch = 100;

    private static readonly Regex RequiredLinkRegex = new(
        @"filedetails/\?id=(?<id>\d+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly HttpClient _http;
    private readonly LogService _log;
    private readonly object _requiredLock = new();
    private readonly Dictionary<ulong, (DateTime At, List<ulong> Items)> _requiredCache = new();
    private readonly Dictionary<ulong, (DateTime At, string Name)> _appNameCache = new();

    public SteamApiClient(LogService log)
    {
        _log = log;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(35) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("SteamWorkshopBrowser/1.0 (+https://steamcommunity.com/)");
    }

    public async Task<IReadOnlyList<ModDetails>> GetPublishedFileDetailsAsync(
        IEnumerable<ulong> ids,
        CancellationToken cancellationToken = default)
    {
        var idList = ids.Where(x => x > 0).Distinct().ToList();
        var result = new List<ModDetails>(idList.Count);
        foreach (var batch in idList.Chunk(MaxBatch))
        {
            var body = new StringBuilder();
            body.Append("itemcount=").Append(batch.Length);
            for (var i = 0; i < batch.Length; i++)
            {
                body.Append("&publishedfileids[").Append(i).Append("]=")
                    .Append(batch[i].ToString(CultureInfo.InvariantCulture));
            }

            var json = await PostFormAsync(DetailsUrl, body.ToString(), cancellationToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("response", out var response) ||
                !response.TryGetProperty("publishedfiledetails", out var detailsArray))
            {
                throw new SteamApiException("Steam API вернул неожиданный ответ GetPublishedFileDetails.");
            }

            foreach (var element in detailsArray.EnumerateArray())
            {
                var details = ParseDetails(element);
                if (details is not null)
                {
                    result.Add(details);
                }
            }
        }

        return result;
    }

    public async Task<ModDetails?> GetPublishedFileDetailsAsync(ulong id, CancellationToken cancellationToken = default)
    {
        var list = await GetPublishedFileDetailsAsync(new[] { id }, cancellationToken).ConfigureAwait(false);
        return list.FirstOrDefault();
    }

    public async Task<IReadOnlyDictionary<ulong, CollectionInfo>> GetCollectionDetailsAsync(
        IEnumerable<ulong> ids,
        CancellationToken cancellationToken = default)
    {
        var idList = ids.Where(x => x > 0).Distinct().ToList();
        var result = new Dictionary<ulong, CollectionInfo>();
        foreach (var batch in idList.Chunk(MaxBatch))
        {
            var body = new StringBuilder();
            body.Append("collectioncount=").Append(batch.Length);
            for (var i = 0; i < batch.Length; i++)
            {
                body.Append("&publishedfileids[").Append(i).Append("]=")
                    .Append(batch[i].ToString(CultureInfo.InvariantCulture));
            }

            var json = await PostFormAsync(CollectionUrl, body.ToString(), cancellationToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("response", out var response) ||
                !response.TryGetProperty("collectiondetails", out var detailsArray))
            {
                continue;
            }

            foreach (var element in detailsArray.EnumerateArray())
            {
                var id = GetUInt64(element, "publishedfileid");
                if (id == 0)
                {
                    continue;
                }

                var collectionResult = GetInt32(element, "result");
                var children = new List<ulong>();
                if (element.TryGetProperty("children", out var childrenArray))
                {
                    foreach (var child in childrenArray.EnumerateArray())
                    {
                        var childId = GetUInt64(child, "publishedfileid");
                        if (childId > 0)
                        {
                            children.Add(childId);
                        }
                    }
                }

                result[id] = new CollectionInfo
                {
                    Id = id,
                    Result = collectionResult,
                    IsCollection = collectionResult == 1 && children.Count > 0,
                    Children = children
                };
            }
        }

        return result;
    }

    public async Task<CollectionInfo> GetCollectionInfoAsync(ulong id, CancellationToken cancellationToken = default)
    {
        var map = await GetCollectionDetailsAsync(new[] { id }, cancellationToken).ConfigureAwait(false);
        return map.TryGetValue(id, out var info)
            ? info
            : new CollectionInfo { Id = id, IsCollection = false, Result = 0 };
    }

    /// <summary>
    /// Steam Web API не отдаёт Required items. Они публично есть только на HTML-странице мода,
    /// поэтому аккуратно вытаскиваем ссылки из блока #RequiredItems (с кэшем).
    /// </summary>
    public async Task<IReadOnlyList<ulong>> GetRequiredItemsAsync(ulong id, CancellationToken cancellationToken = default)
    {
        lock (_requiredLock)
        {
            if (_requiredCache.TryGetValue(id, out var cached) && DateTime.UtcNow - cached.At < TimeSpan.FromMinutes(15))
            {
                return cached.Items;
            }
        }

        try
        {
            var url = $"https://steamcommunity.com/sharedfiles/filedetails/?id={id}&l=english";
            var html = await GetStringWithRetryAsync(url, cancellationToken).ConfigureAwait(false);
            var items = ParseRequiredItems(html, id);
            lock (_requiredLock)
            {
                _requiredCache[id] = (DateTime.UtcNow, items);
            }

            return items;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.Warn($"Не удалось получить Required items для {id}: {ex.Message}");
            lock (_requiredLock)
            {
                _requiredCache[id] = (DateTime.UtcNow, new List<ulong>());
            }

            return Array.Empty<ulong>();
        }
    }

    public async Task<IReadOnlyList<GameSearchResult>> SearchGamesAsync(
        string term,
        string language,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(term))
        {
            return Array.Empty<GameSearchResult>();
        }

        var l = string.Equals(language, "en", StringComparison.OrdinalIgnoreCase) ? "english" : "russian";
        var url = $"{StoreSearchUrl}?term={Uri.EscapeDataString(term)}&l={l}&cc=ru";
        var json = await GetStringWithRetryAsync(url, cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("items", out var items))
        {
            return Array.Empty<GameSearchResult>();
        }

        var results = new List<GameSearchResult>();
        foreach (var item in items.EnumerateArray())
        {
            if (!string.Equals(item.TryGetProperty("type", out var type) ? type.GetString() : null,
                    "app", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var appId = GetUInt32(item, "id");
            if (appId == 0)
            {
                continue;
            }

            results.Add(new GameSearchResult
            {
                AppId = appId,
                Name = item.TryGetProperty("name", out var name) ? name.GetString() ?? appId.ToString() : appId.ToString(),
                TinyImageUrl = item.TryGetProperty("tiny_image", out var image) ? image.GetString() ?? string.Empty : string.Empty
            });
        }

        return results;
    }

    public async Task<string> GetAppNameAsync(uint appId, string language, CancellationToken cancellationToken = default)
    {
        lock (_requiredLock)
        {
            if (_appNameCache.TryGetValue(appId, out var cached) && DateTime.UtcNow - cached.At < TimeSpan.FromHours(24))
            {
                return cached.Name;
            }
        }

        try
        {
            var l = string.Equals(language, "en", StringComparison.OrdinalIgnoreCase) ? "english" : "russian";
            var url = $"{AppDetailsUrl}?appids={appId}&l={l}&cc=ru";
            var json = await GetStringWithRetryAsync(url, cancellationToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.TryGetProperty(appId.ToString(CultureInfo.InvariantCulture), out var app) &&
                app.TryGetProperty("data", out var data) &&
                data.TryGetProperty("name", out var name))
            {
                var value = name.GetString() ?? appId.ToString();
                lock (_requiredLock)
                {
                    _appNameCache[appId] = (DateTime.UtcNow, value);
                }

                return value;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.Warn($"Не удалось получить название игры {appId}: {ex.Message}");
        }

        return $"App {appId}";
    }

    private static ModDetails? ParseDetails(JsonElement element)
    {
        var id = GetUInt64(element, "publishedfileid");
        if (id == 0)
        {
            return null;
        }

        var details = new ModDetails
        {
            Id = id,
            Result = GetInt32(element, "result", 1),
            AppId = GetUInt32(element, "consumer_app_id"),
            CreatorAppId = GetUInt32(element, "creator_app_id"),
            Title = GetString(element, "title"),
            Description = GetString(element, "description"),
            PreviewUrl = GetString(element, "preview_url"),
            FileUrl = GetString(element, "file_url"),
            FileName = GetString(element, "filename"),
            FileSize = GetInt64(element, "file_size"),
            ManifestId = GetUInt64(element, "hcontent_file"),
            FileType = GetInt32(element, "file_type"),
            Banned = GetInt32(element, "banned") != 0,
            BanReason = GetString(element, "ban_reason"),
            Visibility = GetInt32(element, "visibility"),
            TimeCreated = GetInt64(element, "time_created"),
            TimeUpdated = GetInt64(element, "time_updated")
        };

        if (element.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in children.EnumerateArray())
            {
                var childId = GetUInt64(child, "publishedfileid");
                if (childId > 0)
                {
                    details.CollectionChildren.Add(childId);
                }
            }
        }

        return details;
    }

    private static List<ulong> ParseRequiredItems(string html, ulong selfId)
    {
        var marker = html.IndexOf("id=\"RequiredItems\"", StringComparison.OrdinalIgnoreCase);
        if (marker < 0)
        {
            return new List<ulong>();
        }

        var end = html.IndexOf("rightSectionTopTitle", marker + 20, StringComparison.OrdinalIgnoreCase);
        if (end < 0 || end - marker > 100_000)
        {
            end = Math.Min(html.Length, marker + 30_000);
        }

        var segment = html.AsSpan(marker, end - marker).ToString();
        var result = new List<ulong>();
        foreach (Match match in RequiredLinkRegex.Matches(segment))
        {
            if (ulong.TryParse(match.Groups["id"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) &&
                id != selfId && !result.Contains(id))
            {
                result.Add(id);
            }
        }

        return result;
    }

    private async Task<string> PostFormAsync(string url, string body, CancellationToken cancellationToken)
    {
        Exception? last = null;
        for (var attempt = 0; attempt <= 2; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/x-www-form-urlencoded")
                };
                using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken)
                    .ConfigureAwait(false);
                if (IsTransient(response.StatusCode) && attempt < 2)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(500 * (attempt + 1)), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException)
            {
                last = ex;
                if (attempt < 2)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(700 * (attempt + 1)), cancellationToken).ConfigureAwait(false);
                }
            }
        }

        throw new SteamApiException("Не удалось связаться с Steam API.", last);
    }

    private async Task<string> GetStringWithRetryAsync(string url, CancellationToken cancellationToken)
    {
        Exception? last = null;
        for (var attempt = 0; attempt <= 2; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseContentRead, cancellationToken)
                    .ConfigureAwait(false);
                if (IsTransient(response.StatusCode) && attempt < 2)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(500 * (attempt + 1)), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException)
            {
                last = ex;
                if (attempt < 2)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(700 * (attempt + 1)), cancellationToken).ConfigureAwait(false);
                }
            }
        }

        throw new SteamApiException("Steam не ответил на запрос.", last);
    }

    private static bool IsTransient(HttpStatusCode status)
        => status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests
            or HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;

    private static string GetString(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static int GetInt32(JsonElement element, string name, int fallback = 0)
    {
        if (!element.TryGetProperty(name, out var value))
        {
            return fallback;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number => value.TryGetInt32(out var number) ? number : fallback,
            JsonValueKind.String => int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : fallback,
            _ => fallback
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
            JsonValueKind.Number => value.TryGetUInt32(out var number) ? number : 0,
            JsonValueKind.String => uint.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0,
            _ => 0
        };
    }

    private static long GetInt64(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value))
        {
            return 0;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number => value.TryGetInt64(out var number) ? number : 0,
            JsonValueKind.String => long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0,
            _ => 0
        };
    }

    private static ulong GetUInt64(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value))
        {
            return 0;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number => value.TryGetUInt64(out var number) ? number : 0,
            JsonValueKind.String => ulong.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0,
            _ => 0
        };
    }

    public void Dispose() => _http.Dispose();
}
