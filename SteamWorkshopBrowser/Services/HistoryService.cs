using System.Text.Json;
using System.Text.Json.Serialization;
using SteamWorkshopBrowser.Models;

namespace SteamWorkshopBrowser.Services;

public sealed class HistoryService
{
    private readonly AppPaths _paths;
    private readonly LogService _log;
    private readonly object _sync = new();
    private readonly List<HistoryEntry> _entries;
    private readonly JsonSerializerOptions _jsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public HistoryService(AppPaths paths, LogService log)
    {
        _paths = paths;
        _log = log;
        _entries = Load();
    }

    public IReadOnlyList<HistoryEntry> All
    {
        get
        {
            lock (_sync)
            {
                return _entries.ToArray();
            }
        }
    }

    public HistoryEntry? Find(ulong publishedFileId)
    {
        lock (_sync)
        {
            return _entries.FirstOrDefault(x => x.PublishedFileId == publishedFileId);
        }
    }

    public IReadOnlyList<HistoryEntry> ForApp(uint appId)
    {
        lock (_sync)
        {
            return _entries.Where(x => x.AppId == appId).ToArray();
        }
    }

    public void Upsert(HistoryEntry entry)
    {
        lock (_sync)
        {
            _entries.RemoveAll(x => x.PublishedFileId == entry.PublishedFileId);
            _entries.Add(entry);
            SaveLocked();
        }
    }

    public void Remove(ulong publishedFileId)
    {
        lock (_sync)
        {
            if (_entries.RemoveAll(x => x.PublishedFileId == publishedFileId) > 0)
            {
                SaveLocked();
            }
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _entries.Clear();
            SaveLocked();
        }
    }

    private List<HistoryEntry> Load()
    {
        try
        {
            if (!File.Exists(_paths.HistoryFile))
            {
                return new List<HistoryEntry>();
            }

            var json = File.ReadAllText(_paths.HistoryFile);
            return JsonSerializer.Deserialize<List<HistoryEntry>>(json, _jsonOptions) ?? new List<HistoryEntry>();
        }
        catch (Exception ex)
        {
            _log.Error("Не удалось прочитать историю загрузок", ex);
            return new List<HistoryEntry>();
        }
    }

    private void SaveLocked()
    {
        try
        {
            var json = JsonSerializer.Serialize(_entries, _jsonOptions);
            var temp = _paths.HistoryFile + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, _paths.HistoryFile, true);
        }
        catch (Exception ex)
        {
            _log.Error("Не удалось сохранить историю загрузок", ex);
        }
    }
}
