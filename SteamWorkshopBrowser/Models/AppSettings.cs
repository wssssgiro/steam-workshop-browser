using System.Text.Json.Serialization;

namespace SteamWorkshopBrowser.Models;

public enum FolderNamingMode
{
    Title = 0,
    ModId = 1
}

public enum DownloadEngine
{
    Auto = 0,
    SteamKit = 1,
    SteamCmd = 2,
    DirectUrl = 3
}

public sealed class AppSettings
{
    public string Language { get; set; } = "ru";

    /// <summary>Тема оформления: "dark" или "light".</summary>
    public string SelectedTheme { get; set; } = "dark";
    public int MaxParallelDownloads { get; set; } = 2;
    public int MaxRetries { get; set; } = 3;
    public bool AddDependenciesByDefault { get; set; } = true;
    public FolderNamingMode DefaultFolderNaming { get; set; } = FolderNamingMode.Title;
    public bool DefaultMoveAfterDownload { get; set; } = true;
    public DownloadEngine DownloadEngine { get; set; } = DownloadEngine.Auto;
    public string? SteamCmdPath { get; set; }
    public string? LastAppId { get; set; }

    /// <summary>Необязательный JSON-фид обновлений приложения: {"version":"1.1.0","url":"..."}.</summary>
    public string? UpdateFeedUrl { get; set; }

    /// <summary>
    /// GitHub-репозиторий для проверки обновлений в формате "owner/repo".
    /// Если задан, кнопка «Проверить обновления» смотрит последний релиз на GitHub.
    /// </summary>
    public string GitHubRepo { get; set; } = "wssssgiro/steam-workshop-browser";

    /// <summary>Профили путей, отдельные для каждого AppID.</summary>
    public Dictionary<string, GameProfile> Games { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Ширина панели навигации (запоминается между запусками).</summary>
    public double NavWidth { get; set; } = 196;

    /// <summary>Ширина панели корзины.</summary>
    public double CartWidth { get; set; } = 350;

    /// <summary>Показывать ли панель корзины в браузере.</summary>
    public bool CartVisible { get; set; } = true;

    /// <summary>true — корзина слева от браузера, false — справа.</summary>
    public bool CartDockedLeft { get; set; }

    /// <summary>Масштаб интерфейса (1.0 = 100 %). Допустимо 0.8–1.6.</summary>
    public double UiScale { get; set; } = 1.0;

    public GameProfile GetOrCreateProfile(uint appId, string gameName, string defaultRoot)
    {
        var key = appId.ToString();
        if (!Games.TryGetValue(key, out var profile))
        {
            profile = new GameProfile
            {
                AppId = appId,
                GameName = gameName,
                DestinationFolder = Path.Combine(defaultRoot, key),
                FolderNaming = DefaultFolderNaming,
                MoveAfterDownload = DefaultMoveAfterDownload
            };
            Games[key] = profile;
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(gameName))
            {
                profile.GameName = gameName;
            }

            if (string.IsNullOrWhiteSpace(profile.DestinationFolder))
            {
                profile.DestinationFolder = Path.Combine(defaultRoot, key);
            }
        }

        return profile;
    }
}

public sealed class GameProfile
{
    public uint AppId { get; set; }
    public string GameName { get; set; } = string.Empty;
    public string DestinationFolder { get; set; } = string.Empty;
    public FolderNamingMode FolderNaming { get; set; } = FolderNamingMode.Title;
    public bool MoveAfterDownload { get; set; } = true;
}
