using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using SteamWorkshopBrowser.Models;

namespace SteamWorkshopBrowser.Services;

public sealed class UpdateCandidate
{
    public required HistoryEntry Entry { get; init; }
    public required ModDetails Latest { get; init; }
}

public sealed class UpdateCheckResult
{
    public List<UpdateCandidate> Updates { get; } = new();
    public List<string> Warnings { get; } = new();
}

public sealed class AppUpdateInfo
{
    /// <summary>Проверка недоступна: не задан ни GitHub-репозиторий, ни фид обновлений.</summary>
    public bool CheckDisabled { get; init; }

    /// <summary>Последняя версия, которую удалось узнать (или текущая, если её нет).</summary>
    public string? Version { get; init; }

    /// <summary>Страница релиза — открывается кнопкой в настройках.</summary>
    public string? Url { get; init; }

    /// <summary>Заметки к релизу или текст ошибки.</summary>
    public string? Notes { get; init; }

    /// <summary>true, если на GitHub есть релиз новее текущей версии.</summary>
    public bool HasUpdate { get; init; }

    /// <summary>Сообщение об ошибке проверки (сеть, 404 и т.п.), если проверка не удалась.</summary>
    public string? Error { get; init; }
}

/// <summary>Проверка обновлений модов по истории и (необязательно) обновлений приложения.</summary>
public sealed class UpdateService
{
    private static readonly HttpClient Http = CreateClient();
    private readonly SteamApiClient _api;
    private readonly SettingsService _settings;
    private readonly LogService _log;

    public UpdateService(SteamApiClient api, SettingsService settings, LogService log)
    {
        _api = api;
        _settings = settings;
        _log = log;
    }

    public string CurrentVersion =>
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";

    public async Task<UpdateCheckResult> CheckModUpdatesAsync(
        IReadOnlyCollection<HistoryEntry> history,
        CancellationToken cancellationToken = default)
    {
        var result = new UpdateCheckResult();
        var entries = history.Where(x => x.PublishedFileId > 0).DistinctBy(x => x.PublishedFileId).ToList();
        if (entries.Count == 0)
        {
            return result;
        }

        try
        {
            var latest = await _api
                .GetPublishedFileDetailsAsync(entries.Select(x => x.PublishedFileId), cancellationToken)
                .ConfigureAwait(false);
            var byId = latest.ToDictionary(x => x.Id);

            foreach (var entry in entries)
            {
                if (!byId.TryGetValue(entry.PublishedFileId, out var details))
                {
                    result.Warnings.Add($"Мод {entry.PublishedFileId} больше недоступен.");
                    continue;
                }

                if (!details.IsAvailable)
                {
                    result.Warnings.Add($"Мод «{entry.Title}» сейчас недоступен.");
                    continue;
                }

                var changed = entry.ManifestId != 0 && details.ManifestId != 0 && details.ManifestId != entry.ManifestId;
                if (!changed && entry.ManifestId == 0 && details.TimeUpdated > 0 && entry.DownloadedAtUtc.Ticks > 0)
                {
                    var downloadedUnix = new DateTimeOffset(
                        DateTime.SpecifyKind(entry.DownloadedAtUtc, DateTimeKind.Utc)).ToUnixTimeSeconds();
                    changed = details.TimeUpdated > downloadedUnix + 60;
                }

                if (changed)
                {
                    result.Updates.Add(new UpdateCandidate { Entry = entry, Latest = details });
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.Warn("Не удалось проверить обновления модов: " + ex.Message);
            result.Warnings.Add("Не удалось проверить обновления: " + ex.Message);
        }

        return result;
    }

    /// <summary>
    /// Проверка обновлений приложения: сначала явный JSON-фид (если настроен),
    /// иначе — последний релиз в GitHub-репозитории из настроек.
    /// </summary>
    public async Task<AppUpdateInfo> CheckAppUpdateAsync(CancellationToken cancellationToken = default)
    {
        var feed = _settings.Settings.UpdateFeedUrl;
        if (!string.IsNullOrWhiteSpace(feed))
        {
            return await CheckFeedAsync(feed.Trim(), cancellationToken).ConfigureAwait(false);
        }

        var repo = NormalizeRepo(_settings.Settings.GitHubRepo);
        if (repo is null)
        {
            return new AppUpdateInfo { CheckDisabled = true, Version = CurrentVersion };
        }

        return await CheckGitHubReleaseAsync(repo, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Приводит "owner/repo" или полный URL GitHub к виду "owner/repo".</summary>
    private static string? NormalizeRepo(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.Trim();
        if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Host.Contains("github.com", StringComparison.OrdinalIgnoreCase))
        {
            text = uri.AbsolutePath.Trim('/');
        }
        else
        {
            text = text.Trim('/');
        }

        if (text.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
        {
            text = text[..^4];
        }

        var parts = text.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 ? $"{parts[0]}/{parts[1]}" : null;
    }

    private async Task<AppUpdateInfo> CheckFeedAsync(string feed, CancellationToken cancellationToken)
    {
        try
        {
            var json = await Http.GetStringAsync(feed, cancellationToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;

            var versionText = root.TryGetProperty("version", out var version) ? version.GetString() : null;
            var url = root.TryGetProperty("url", out var urlElement) ? urlElement.GetString() : null;
            var notes = root.TryGetProperty("notes", out var notesElement) ? notesElement.GetString() : null;

            var hasUpdate = IsNewer(versionText, out var parsed);
            return new AppUpdateInfo
            {
                Version = hasUpdate ? versionText : CurrentVersion,
                Url = hasUpdate ? url : null,
                Notes = notes,
                HasUpdate = hasUpdate
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.Warn("Не удалось проверить обновление приложения по фиду: " + ex.Message);
            return new AppUpdateInfo { Version = CurrentVersion, Error = ex.Message };
        }
    }

    private async Task<AppUpdateInfo> CheckGitHubReleaseAsync(string repo, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                $"https://api.github.com/repos/{repo}/releases/latest");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");

            using var response = await Http.SendAsync(request, cancellationToken).ConfigureAwait(false);

            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                _log.Warn($"GitHub: у репозитория {repo} нет релизов (или репозиторий не существует).");
                return new AppUpdateInfo
                {
                    Version = CurrentVersion,
                    Error = $"Релизы {repo} не найдены. Проверьте название репозитория в настройках.",
                    Url = $"https://github.com/{repo}/releases"
                };
            }

            response.EnsureSuccessStatusCode();

            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;

            var tag = root.TryGetProperty("tag_name", out var tagElement) ? tagElement.GetString() : null;
            var htmlUrl = root.TryGetProperty("html_url", out var urlElement) ? urlElement.GetString() : null;
            var body = root.TryGetProperty("body", out var bodyElement) ? bodyElement.GetString() : null;
            var name = root.TryGetProperty("name", out var nameElement) ? nameElement.GetString() : null;

            var hasUpdate = IsNewer(tag, out _);
            _log.Info($"GitHub: последний релиз {repo} — {tag ?? "без тега"}, текущая версия {CurrentVersion}, обновление: {(hasUpdate ? "есть" : "нет")}.");

            return new AppUpdateInfo
            {
                Version = hasUpdate ? CleanVersion(tag) : CurrentVersion,
                Url = htmlUrl,
                Notes = string.IsNullOrWhiteSpace(body) ? name : body,
                HasUpdate = hasUpdate
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.Warn($"Не удалось проверить релизы GitHub ({repo}): " + ex.Message);
            return new AppUpdateInfo
            {
                Version = CurrentVersion,
                Error = "Не удалось связаться с GitHub: " + ex.Message,
                Url = $"https://github.com/{repo}/releases"
            };
        }
    }

    /// <summary>Сравнивает тег/версию с текущей версией приложения.</summary>
    private bool IsNewer(string? candidate, out Version? parsed)
    {
        parsed = null;
        var cleaned = CleanVersion(candidate);
        if (string.IsNullOrWhiteSpace(cleaned) || !Version.TryParse(cleaned, out var latest))
        {
            return false;
        }

        parsed = latest;
        if (!Version.TryParse(CurrentVersion, out var current))
        {
            return false;
        }

        return latest > current;
    }

    /// <summary>Убирает префикс "v" и суффиксы вида "-beta.1", оставляя числовую версию.</summary>
    private static string? CleanVersion(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.Trim();
        if (text.StartsWith('v') || text.StartsWith('V'))
        {
            text = text[1..];
        }

        var dash = text.IndexOf('-');
        if (dash > 0)
        {
            text = text[..dash];
        }

        return text;
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SteamWorkshopBrowser/1.0 (+https://github.com)");
        return client;
    }
}
