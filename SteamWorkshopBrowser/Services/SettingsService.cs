using System.Text.Json;
using System.Text.Json.Serialization;
using SteamWorkshopBrowser.Models;

namespace SteamWorkshopBrowser.Services;

public sealed class SettingsService
{
    private readonly AppPaths _paths;
    private readonly LogService _log;
    private readonly object _sync = new();
    private readonly JsonSerializerOptions _jsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public SettingsService(AppPaths paths, LogService log)
    {
        _paths = paths;
        _log = log;
        Settings = Load();
    }

    public AppSettings Settings { get; private set; }

    public GameProfile GetOrCreateProfile(uint appId, string gameName)
        => Settings.GetOrCreateProfile(appId, gameName, _paths.DefaultModsRoot);

    public void Save()
    {
        lock (_sync)
        {
            try
            {
                var json = JsonSerializer.Serialize(Settings, _jsonOptions);
                var temp = _paths.SettingsFile + ".tmp";
                File.WriteAllText(temp, json);
                File.Move(temp, _paths.SettingsFile, true);
            }
            catch (Exception ex)
            {
                _log.Error("Не удалось сохранить настройки", ex);
            }
        }
    }

    private AppSettings Load()
    {
        try
        {
            if (!File.Exists(_paths.SettingsFile))
            {
                var fresh = new AppSettings();
                Settings = fresh;
                Save();
                return fresh;
            }

            var json = File.ReadAllText(_paths.SettingsFile);
            var settings = JsonSerializer.Deserialize<AppSettings>(json, _jsonOptions) ?? new AppSettings();
            settings.Games ??= new Dictionary<string, GameProfile>(StringComparer.OrdinalIgnoreCase);
            settings.MaxParallelDownloads = Math.Clamp(settings.MaxParallelDownloads, 1, 8);
            settings.MaxRetries = Math.Clamp(settings.MaxRetries, 0, 10);
            settings.UiScale = Math.Clamp(settings.UiScale <= 0 ? 1.0 : settings.UiScale, 0.8, 1.6);
            return settings;
        }
        catch (Exception ex)
        {
            _log.Error("Не удалось прочитать настройки, используются значения по умолчанию", ex);
            return new AppSettings();
        }
    }
}
