using System.IO;
using SteamWorkshopBrowser.Helpers;
using SteamWorkshopBrowser.Models;

namespace SteamWorkshopBrowser.Services;

public enum AnonymousSupport
{
    Allowed,
    Blocked,
    Unknown
}

public sealed class GamePreset
{
    public uint AppId { get; init; }
    public required string Name { get; init; }
    public AnonymousSupport AnonymousStatus { get; init; }
    public string? RecommendedPath { get; init; }
    public string? ModsSubfolder { get; init; }
    public bool UnpackGma { get; init; }
    public bool RequiresParadoxDescriptor { get; init; }
    public bool UnpackProjectZomboidMods { get; init; }
    public string Description { get; init; } = string.Empty;
}

public sealed class GamePresetsService
{
    private readonly Dictionary<uint, GamePreset> _presets = new();
    private readonly Dictionary<uint, AnonymousSupport> _dynamicStatuses = new();

    public event Action<uint, AnonymousSupport>? AnonymousStatusChanged;

    public GamePresetsService()
    {
        RegisterPresets();
    }

    private void RegisterPresets()
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var myDocuments = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        // 1. RimWorld (294100) — анонимная загрузка разрешена
        Add(new GamePreset
        {
            AppId = 294100,
            Name = "RimWorld",
            AnonymousStatus = AnonymousSupport.Allowed,
            RecommendedPath = null,
            ModsSubfolder = "Mods",
            Description = "Valve разрешает прямое анонимное скачивание модов. Папка модов: <КаталогИгры>\\Mods."
        });

        // 2. Project Zomboid (108600) — моды кладутся в %USERPROFILE%\Zomboid\mods
        Add(new GamePreset
        {
            AppId = 108600,
            Name = "Project Zomboid",
            AnonymousStatus = AnonymousSupport.Blocked,
            RecommendedPath = Path.Combine(userProfile, "Zomboid", "mods"),
            UnpackProjectZomboidMods = true,
            Description = "Папка модов: %USERPROFILE%\\Zomboid\\mods. Вложенные подмоды из папки 'mods' извлекаются автоматически."
        });

        // 3. Stellaris (281990) — Paradox game (требует .mod дескриптор)
        Add(new GamePreset
        {
            AppId = 281990,
            Name = "Stellaris",
            AnonymousStatus = AnonymousSupport.Blocked,
            RecommendedPath = Path.Combine(myDocuments, "Paradox Interactive", "Stellaris", "mod"),
            RequiresParadoxDescriptor = true,
            Description = "Папка: Documents\\Paradox Interactive\\Stellaris\\mod. Автоматически генерируется дескриптор .mod для лаунчера."
        });

        // 4. Hearts of Iron IV (394360) — Paradox game
        Add(new GamePreset
        {
            AppId = 394360,
            Name = "Hearts of Iron IV",
            AnonymousStatus = AnonymousSupport.Blocked,
            RecommendedPath = Path.Combine(myDocuments, "Paradox Interactive", "Hearts of Iron IV", "mod"),
            RequiresParadoxDescriptor = true,
            Description = "Папка: Documents\\Paradox Interactive\\Hearts of Iron IV\\mod. Генерируется дескриптор .mod."
        });

        // 5. Crusader Kings III (1158310) — Paradox game
        Add(new GamePreset
        {
            AppId = 1158310,
            Name = "Crusader Kings III",
            AnonymousStatus = AnonymousSupport.Blocked,
            RecommendedPath = Path.Combine(myDocuments, "Paradox Interactive", "Crusader Kings III", "mod"),
            RequiresParadoxDescriptor = true,
            Description = "Папка: Documents\\Paradox Interactive\\Crusader Kings III\\mod. Генерируется дескриптор .mod."
        });

        // 6. Garry's Mod (4000) — анонимное скачивание разрешено Valve! GMA распаковывается в garrysmod\addons
        Add(new GamePreset
        {
            AppId = 4000,
            Name = "Garry's Mod",
            AnonymousStatus = AnonymousSupport.Allowed,
            RecommendedPath = null,
            ModsSubfolder = @"garrysmod\addons",
            UnpackGma = true,
            Description = "Анонимное скачивание модов через Steam доступно. GMA-архивы автоматически распаковываются в garrysmod\\addons."
        });

        // 7. Teardown (1167630)
        Add(new GamePreset
        {
            AppId = 1167630,
            Name = "Teardown",
            AnonymousStatus = AnonymousSupport.Blocked,
            RecommendedPath = Path.Combine(localAppData, "Teardown", "mods"),
            ModsSubfolder = "mods",
            Description = "Стандартная папка модов игры: %LOCALAPPDATA%\\Teardown\\mods или подпапка mods игры."
        });

        // 8. People Playground (1118200)
        Add(new GamePreset
        {
            AppId = 1118200,
            Name = "People Playground",
            AnonymousStatus = AnonymousSupport.Blocked,
            RecommendedPath = null,
            ModsSubfolder = "Mods",
            Description = "Моды помещаются в подпапку 'Mods' в каталоге установленной игры."
        });

        // 9. Cities: Skylines (255710)
        Add(new GamePreset
        {
            AppId = 255710,
            Name = "Cities: Skylines",
            AnonymousStatus = AnonymousSupport.Blocked,
            RecommendedPath = Path.Combine(localAppData, "Colossal Order", "Cities_Skylines", "Addons", "Mods"),
            Description = "Папка: %LOCALAPPDATA%\\Colossal Order\\Cities_Skylines\\Addons\\Mods."
        });

        // 10. Kenshi (233860) — анонимная загрузка разрешена
        Add(new GamePreset
        {
            AppId = 233860,
            Name = "Kenshi",
            AnonymousStatus = AnonymousSupport.Allowed,
            RecommendedPath = null,
            ModsSubfolder = "mods",
            Description = "Анонимное скачивание модов через Steam разрешено. Папка модов: <КаталогИгры>\\mods."
        });

        // 11. Barotrauma (602960) — анонимная загрузка разрешена
        Add(new GamePreset
        {
            AppId = 602960,
            Name = "Barotrauma",
            AnonymousStatus = AnonymousSupport.Allowed,
            RecommendedPath = Path.Combine(localAppData, "Daedalic Entertainment GmbH", "Barotrauma", "WorkshopMods", "Installed"),
            Description = "Анонимное скачивание разрешено. Папка: %LOCALAPPDATA%\\Daedalic Entertainment GmbH\\Barotrauma\\WorkshopMods\\Installed."
        });

        // 12. Ravenfield (636480) — анонимная загрузка разрешена
        Add(new GamePreset
        {
            AppId = 636480,
            Name = "Ravenfield",
            AnonymousStatus = AnonymousSupport.Allowed,
            RecommendedPath = null,
            ModsSubfolder = @"ravenfield_Data\Mods",
            Description = "Анонимное скачивание разрешено. Папка: <КаталогИгры>\\ravenfield_Data\\Mods."
        });

        // 13. Left 4 Dead 2 (550) — анонимная загрузка разрешена
        Add(new GamePreset
        {
            AppId = 550,
            Name = "Left 4 Dead 2",
            AnonymousStatus = AnonymousSupport.Allowed,
            RecommendedPath = null,
            ModsSubfolder = @"left4dead2\addons\workshop",
            Description = "Анонимное скачивание разрешено. Моды: <КаталогИгры>\\left4dead2\\addons\\workshop."
        });

        // 14. Arma 3 (107410)
        Add(new GamePreset
        {
            AppId = 107410,
            Name = "Arma 3",
            AnonymousStatus = AnonymousSupport.Blocked,
            RecommendedPath = null,
            Description = "Valve блокирует анонимный доступ к воркшопу Arma 3. Моды обычно хранятся в подпапках вида @mod."
        });

        // 15. DayZ (221100)
        Add(new GamePreset
        {
            AppId = 221100,
            Name = "DayZ",
            AnonymousStatus = AnonymousSupport.Blocked,
            RecommendedPath = null,
            Description = "Valve блокирует анонимный доступ к воркшопу DayZ. Требуется владение игрой или внешнее зеркало."
        });
    }

    private void Add(GamePreset preset)
    {
        _presets[preset.AppId] = preset;
    }

    public GamePreset? GetPreset(uint appId)
    {
        return _presets.TryGetValue(appId, out var preset) ? preset : null;
    }

    /// <summary>
    /// Возвращает статус анонимной загрузки.
    /// По умолчанию применяется оптимистичный подход (Allowed), пока реальный запрос к Steam не покажет обратное.
    /// </summary>
    public AnonymousSupport GetAnonymousStatus(uint appId)
    {
        if (appId == 0)
        {
            return AnonymousSupport.Unknown;
        }

        if (_dynamicStatuses.TryGetValue(appId, out var dynamicStatus))
        {
            return dynamicStatus;
        }

        if (_presets.TryGetValue(appId, out var preset))
        {
            return preset.AnonymousStatus;
        }

        return AnonymousSupport.Allowed;
    }

    /// <summary>
    /// Обновляет статус анонимности на основе реального результата загрузки из Steam.
    /// </summary>
    public void RecordDownloadOutcome(uint appId, bool success, DownloadFailureKind? failureKind)
    {
        if (appId == 0)
        {
            return;
        }

        AnonymousSupport newStatus;
        if (success)
        {
            newStatus = AnonymousSupport.Allowed;
        }
        else if (failureKind == DownloadFailureKind.GameNotOwned || failureKind == DownloadFailureKind.LoginRequired)
        {
            newStatus = AnonymousSupport.Blocked;
        }
        else
        {
            return;
        }

        var changed = !_dynamicStatuses.TryGetValue(appId, out var current) || current != newStatus;
        _dynamicStatuses[appId] = newStatus;

        if (changed)
        {
            AnonymousStatusChanged?.Invoke(appId, newStatus);
        }
    }

    public string? GetRecommendedPath(uint appId)
    {
        return _presets.TryGetValue(appId, out var preset) ? preset.RecommendedPath : null;
    }

    public bool IsParadoxGame(uint appId)
    {
        return _presets.TryGetValue(appId, out var preset) && preset.RequiresParadoxDescriptor;
    }

    /// <summary>
    /// Генерирует дескриптор .mod для игр Paradox (Stellaris, HOI4, CK3),
    /// необходимый игровым лаунчерам для распознавания мода.
    /// </summary>
    public void EnsureParadoxDescriptor(string destinationFolder, string modFolderName, string modTitle, ulong modId)
    {
        try
        {
            var parentDir = Path.GetDirectoryName(destinationFolder);
            if (string.IsNullOrWhiteSpace(parentDir) || !Directory.Exists(parentDir))
            {
                return;
            }

            var descriptorName = $"{modFolderName}.mod";
            var descriptorPath = Path.Combine(parentDir, descriptorName);

            // Если внутри самого мода уже есть descriptor.mod, переиспользуем его метаданные
            var innerDescriptor = Path.Combine(destinationFolder, "descriptor.mod");
            if (File.Exists(innerDescriptor))
            {
                var content = File.ReadAllText(innerDescriptor);
                // Заменяем или добавляем path
                if (!content.Contains("path=", StringComparison.OrdinalIgnoreCase))
                {
                    content += $"\npath=\"mod/{modFolderName}\"\n";
                }

                File.WriteAllText(descriptorPath, content);
            }
            else
            {
                var content = $"name=\"{modTitle}\"\npath=\"mod/{modFolderName}\"\nsupported_version=\"*\"\nremote_file_id=\"{modId}\"\n";
                File.WriteAllText(descriptorPath, content);
            }
        }
        catch
        {
            // Ошибка генерации дескриптора не должна ломать всю загрузку.
        }
    }
}
