using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using SteamWorkshopBrowser.Helpers;
using SteamWorkshopBrowser.Models;

namespace SteamWorkshopBrowser.Services;

public static class InstalledModsScanner
{
    private static readonly Regex FolderIdRegex = new(@"\[(\d{6,12})\]", RegexOptions.Compiled);
    private static readonly Regex PureDigitsRegex = new(@"^\d{6,12}$", RegexOptions.Compiled);

    public static List<InstalledModItem> Scan(string destinationFolder, uint appId, HistoryService history)
    {
        var result = new List<InstalledModItem>();
        if (string.IsNullOrWhiteSpace(destinationFolder) || !Directory.Exists(destinationFolder))
        {
            return result;
        }

        var historyEntries = history.All;
        var subDirs = Directory.GetDirectories(destinationFolder);

        foreach (var dir in subDirs)
        {
            try
            {
                var dirInfo = new DirectoryInfo(dir);
                var folderName = dirInfo.Name;
                ulong modId = 0;
                var title = folderName;
                var author = string.Empty;
                var version = string.Empty;

                // 1. Извлечение ID из названия папки вида "ModName [12345678]" или "12345678"
                var match = FolderIdRegex.Match(folderName);
                if (match.Success && ulong.TryParse(match.Groups[1].Value, out var parsedId))
                {
                    modId = parsedId;
                    title = folderName.Substring(0, match.Index).Trim();
                }
                else if (PureDigitsRegex.IsMatch(folderName) && ulong.TryParse(folderName, out var digitId))
                {
                    modId = digitId;
                }

                // 2. Специфика RimWorld: About/About.xml
                var aboutXmlPath = Path.Combine(dir, "About", "About.xml");
                if (File.Exists(aboutXmlPath))
                {
                    try
                    {
                        var xml = XDocument.Load(aboutXmlPath);
                        var meta = xml.Root?.Element("ModMetaData") ?? xml.Root;
                        var xmlName = meta?.Element("name")?.Value?.Trim();
                        var xmlAuthor = meta?.Element("author")?.Value?.Trim();
                        if (!string.IsNullOrWhiteSpace(xmlName))
                        {
                            title = xmlName;
                        }
                        if (!string.IsNullOrWhiteSpace(xmlAuthor))
                        {
                            author = xmlAuthor;
                        }

                        var versions = meta?.Element("supportedVersions")?.Elements("li").Select(x => x.Value.Trim()).ToList();
                        if (versions != null && versions.Count > 0)
                        {
                            version = string.Join(", ", versions);
                        }
                    }
                    catch
                    {
                        // Игнорируем ошибки XML
                    }
                }

                // 3. Специфика Project Zomboid: mod.info
                var modInfoPath = Path.Combine(dir, "mod.info");
                if (File.Exists(modInfoPath))
                {
                    try
                    {
                        var lines = File.ReadAllLines(modInfoPath);
                        foreach (var rawLine in lines)
                        {
                            var line = rawLine.Trim();
                            if (line.StartsWith("name=", StringComparison.OrdinalIgnoreCase))
                            {
                                var n = line.Substring(5).Trim();
                                if (!string.IsNullOrWhiteSpace(n))
                                {
                                    title = n;
                                }
                            }
                            else if (line.StartsWith("author=", StringComparison.OrdinalIgnoreCase))
                            {
                                author = line.Substring(7).Trim();
                            }
                            else if (line.StartsWith("version=", StringComparison.OrdinalIgnoreCase))
                            {
                                version = line.Substring(8).Trim();
                            }
                        }
                    }
                    catch
                    {
                        // Игнорируем ошибки чтения mod.info
                    }
                }

                // 4. Специфика Paradox: descriptor.mod
                var descriptorPath = Path.Combine(dir, "descriptor.mod");
                if (File.Exists(descriptorPath))
                {
                    try
                    {
                        var lines = File.ReadAllLines(descriptorPath);
                        foreach (var rawLine in lines)
                        {
                            var line = rawLine.Trim();
                            if (line.StartsWith("name=", StringComparison.OrdinalIgnoreCase))
                            {
                                title = line.Substring(5).Trim('"', ' ', '\t');
                            }
                            else if (line.StartsWith("supported_version=", StringComparison.OrdinalIgnoreCase))
                            {
                                version = line.Substring(18).Trim('"', ' ', '\t');
                            }
                            else if (line.StartsWith("remote_file_id=", StringComparison.OrdinalIgnoreCase))
                            {
                                var idStr = line.Substring(15).Trim('"', ' ', '\t');
                                if (ulong.TryParse(idStr, out var dId))
                                {
                                    modId = dId;
                                }
                            }
                        }
                    }
                    catch
                    {
                        // Игнорируем
                    }
                }

                // 5. Проверка по истории загрузок (если мод скачивался через программу)
                var hist = historyEntries.FirstOrDefault(x =>
                    string.Equals(x.DestinationPath, dir, StringComparison.OrdinalIgnoreCase) ||
                    (modId > 0 && x.PublishedFileId == modId));

                if (hist != null)
                {
                    if (modId == 0)
                    {
                        modId = hist.PublishedFileId;
                    }
                    if (string.IsNullOrWhiteSpace(title) || title == folderName)
                    {
                        title = hist.Title;
                    }
                }

                // Подсчет размера папки
                var size = DirectorySize(dir);
                var lastWrite = dirInfo.LastWriteTime;

                result.Add(new InstalledModItem
                {
                    Id = modId,
                    Title = string.IsNullOrWhiteSpace(title) ? folderName : title,
                    FolderName = folderName,
                    FullPath = dir,
                    Size = size,
                    SizeText = FileSystemHelpers.FormatBytes(size),
                    DateModified = lastWrite,
                    DateText = lastWrite.ToString("g"),
                    Author = author,
                    Version = version
                });
            }
            catch
            {
                // Пропускаем проблемные директории
            }
        }

        return result.OrderBy(x => x.Title).ToList();
    }

    private static long DirectorySize(string path)
    {
        try
        {
            var files = Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories);
            long total = 0;
            foreach (var file in files)
            {
                try
                {
                    total += new FileInfo(file).Length;
                }
                catch
                {
                    // Игнорируем файлы с отказом в доступе
                }
            }
            return total;
        }
        catch
        {
            return 0;
        }
    }
}
