using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using SteamWorkshopBrowser.Helpers;
using SteamWorkshopBrowser.Models;

namespace SteamWorkshopBrowser.Services;

/// <summary>
/// Очередь загрузок: ограничение параллельности, пауза, отмена, повторы,
/// выбор канала (SteamKit → SteamCMD → direct URL), перемещение в папку игры,
/// история и общий/индивидуальный прогресс.
/// </summary>
public sealed partial class DownloadOrchestrator : ObservableObject
{
    private readonly AppPaths _paths;
    private readonly SettingsService _settings;
    private readonly HistoryService _history;
    private readonly LocalizationService _loc;
    private readonly LogService _log;
    private readonly GamePresetsService _presets;
    private readonly IReadOnlyDictionary<DownloadSource, IModDownloader> _downloaders;
    private readonly Dispatcher _dispatcher;
    private readonly object _queueLock = new();
    private readonly Queue<DownloadJobItem> _queue = new();
    private int _running;
    private bool _globalPaused;

    public DownloadOrchestrator(
        AppPaths paths,
        SettingsService settings,
        HistoryService history,
        LocalizationService loc,
        LogService log,
        GamePresetsService presets,
        IEnumerable<IModDownloader> downloaders)
    {
        _paths = paths;
        _settings = settings;
        _history = history;
        _loc = loc;
        _log = log;
        _presets = presets;
        _downloaders = downloaders.ToDictionary(x => x.Source);
        _dispatcher = System.Windows.Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
    }

    public ObservableCollection<DownloadJobItem> Items { get; } = new();

    public event Action? StateChanged;

    [ObservableProperty]
    private double _overallProgress;

    [ObservableProperty]
    private int _activeCount;

    [ObservableProperty]
    private int _queuedCount;

    [ObservableProperty]
    private bool _hasActive;

    [ObservableProperty]
    private bool _isPaused;

    public int CompletedCount => Items.Count(x => x.Status == DownloadStatus.Completed);

    public int WaitingForLoginCount => Items.Count(x => x.Status == DownloadStatus.WaitingForLogin);

    /// <summary>Добавляет моды в очередь. Возвращает количество реально добавленных.</summary>
    public async Task<int> EnqueueAsync(
        IEnumerable<ModDetails> mods,
        string gameName,
        bool force = false,
        CancellationToken cancellationToken = default)
    {
        var candidates = mods.Where(x => x.Id > 0).GroupBy(x => x.Id).Select(g => g.First()).ToList();
        if (candidates.Count == 0)
        {
            return 0;
        }

        var added = new List<DownloadJobItem>();
        await _dispatcher.InvokeAsync(() =>
        {
            foreach (var details in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var existing = Items.FirstOrDefault(x => x.Id == details.Id);
                if (existing is not null)
                {
                    // Активную или ожидающую задачу не трогаем: второй экземпляр того же мода
                    // привёл бы к параллельной записи в одну папку и повреждению файлов.
                    if (!existing.IsFinished)
                    {
                        continue;
                    }

                    if (!force && existing.Status is not (DownloadStatus.Cancelled or DownloadStatus.Failed))
                    {
                        continue;
                    }

                    Items.Remove(existing);
                    if (!existing.IsRunning)
                    {
                        existing.Cancellation.Dispose();
                    }
                }

                var item = new DownloadJobItem
                {
                    Details = details,
                    GameName = gameName
                };

                item.StageKey = "queued";
                item.StageText = _loc.Get("Stage_Queued");
                item.Status = DownloadStatus.Queued;
                item.StatusText = _loc.Get("Status_Queued");

                if (_globalPaused)
                {
                    item.PauseGate.Pause();
                    item.IsPaused = true;
                }

                Items.Add(item);
                added.Add(item);
            }

            RefreshAggregate();
        });

        foreach (var item in added)
        {
            Schedule(item);
        }

        if (added.Count > 0)
        {
            _log.Info($"В очередь загрузок добавлено {added.Count} мод(ов).");
        }

        return added.Count;
    }

    public void Pause()
    {
        _globalPaused = true;
        IsPaused = true;
        foreach (var item in Items.Where(x => !x.IsFinished))
        {
            item.PauseGate.Pause();
            item.IsPaused = true;
            if (item.Status == DownloadStatus.Downloading)
            {
                SetStatus(item, DownloadStatus.Paused, null, _loc.Get("Msg_Paused"));
            }
        }

        RaiseState();
    }

    public void Resume()
    {
        _globalPaused = false;
        IsPaused = false;
        foreach (var item in Items.Where(x => x.IsPaused && !x.IsFinished))
        {
            item.PauseGate.Resume();
            item.IsPaused = false;
            if (item.Status == DownloadStatus.Paused)
            {
                SetStatus(item, DownloadStatus.Downloading, null, null);
            }
        }

        RaiseState();
    }

    public void PauseItem(DownloadJobItem item)
    {
        if (item.IsFinished)
        {
            return;
        }

        item.PauseGate.Pause();
        item.IsPaused = true;
        if (item.Status == DownloadStatus.Downloading)
        {
            SetStatus(item, DownloadStatus.Paused, null, _loc.Get("Msg_Paused"));
        }

        RaiseState();
    }

    public void ResumeItem(DownloadJobItem item)
    {
        item.PauseGate.Resume();
        item.IsPaused = false;
        if (item.Status == DownloadStatus.Paused)
        {
            SetStatus(item, DownloadStatus.Downloading, null, null);
        }

        RaiseState();
    }

    public void Cancel(DownloadJobItem item)
    {
        if (item.IsFinished)
        {
            return;
        }

        item.IsLoginRequired = false;
        item.Cancel();
        SetStatus(item, DownloadStatus.Cancelled, null, _loc.Get("Msg_Cancelled"));
        RaiseState();
    }

    public void CancelAll()
    {
        foreach (var item in Items.Where(x => !x.IsFinished).ToArray())
        {
            Cancel(item);
        }
    }

    public void Retry(DownloadJobItem item)
    {
        if (!item.CanRetry && item.Status != DownloadStatus.WaitingForLogin)
        {
            return;
        }

        item.ResetForRetry();
        item.Context = null;
        SetStatus(item, DownloadStatus.Queued, null, _loc.Get("Msg_Queued"));
        Schedule(item);
        RaiseState();
    }

    public void RetryWaitingForLogin()
    {
        foreach (var item in Items.Where(x => x.Status == DownloadStatus.WaitingForLogin).ToArray())
        {
            Retry(item);
        }
    }

    public void ClearFinished()
    {
        _dispatcher.Invoke(() =>
        {
            foreach (var item in Items.Where(x => x.IsFinished && !x.IsRunning).ToArray())
            {
                Items.Remove(item);
                item.Cancellation.Dispose();
            }

            RefreshAggregate();
        });
    }

    public void RefreshLocalizedTexts()
    {
        _dispatcher.Invoke(() =>
        {
            foreach (var item in Items)
            {
                item.StatusText = _loc.Get(StatusKey(item.Status));
                item.StageText = string.IsNullOrEmpty(item.StageKey) ? string.Empty : _loc.Get(StageKey(item.StageKey));
            }

            RefreshAggregate();
        });
    }

    private void Schedule(DownloadJobItem item)
    {
        lock (_queueLock)
        {
            // Повтор (Retry) может прийти раньше, чем Pump заберёт отменённую задачу.
            // Очередь хранит тот же объект, поэтому второй экземпляр не нужен.
            if (_queue.Contains(item))
            {
                return;
            }

            _queue.Enqueue(item);
            PumpLocked();
        }
    }

    private void PumpLocked()
    {
        var max = Math.Clamp(_settings.Settings.MaxParallelDownloads, 1, 8);
        while (_running < max && _queue.Count > 0)
        {
            var item = _queue.Dequeue();
            if (item.Cancellation.IsCancellationRequested || item.Status == DownloadStatus.Cancelled)
            {
                continue;
            }

            _running++;
            _ = Task.Run(() => RunJobAsync(item));
        }
    }

    private async Task RunJobAsync(DownloadJobItem item)
    {
        item.IsRunning = true;
        try
        {
            item.Attempt++;
            var context = BuildContext(item);
            item.Context = context;

            if (!HasEnoughDiskSpace(context))
            {
                SetStatus(item, DownloadStatus.DiskFull, null, _loc.Get("Err_DiskFull"));
                return;
            }

            var chain = BuildChain(context);
            if (chain.Count == 0)
            {
                SetStatus(item, DownloadStatus.Failed, null, _loc.Get("Err_NoDownloader"));
                return;
            }

            var maxRetries = Math.Clamp(_settings.Settings.MaxRetries, 0, 10);
            ModDownloadException? lastError = null;

            for (var attempt = 0; attempt <= maxRetries; attempt++)
            {
                if (item.Cancellation.IsCancellationRequested)
                {
                    SetStatus(item, DownloadStatus.Cancelled, null, _loc.Get("Msg_Cancelled"));
                    return;
                }

                if (attempt > 0)
                {
                    item.Attempt = attempt + 1;
                    SetStatus(item, DownloadStatus.Queued, null, _loc.Format("Msg_RetryAttempt", attempt, maxRetries));
                    await Task.Delay(TimeSpan.FromSeconds(Math.Min(10, 1.5 * attempt)), item.Cancellation.Token)
                        .ConfigureAwait(false);
                }

                var sawLoginRequired = false;
                var sawGameNotOwned = false;

                foreach (var downloader in chain)
                {
                    if (item.Cancellation.IsCancellationRequested)
                    {
                        SetStatus(item, DownloadStatus.Cancelled, null, _loc.Get("Msg_Cancelled"));
                        return;
                    }

                    if (item.PauseGate.IsPaused)
                    {
                        await item.PauseGate.WaitIfPausedAsync(item.Cancellation.Token).ConfigureAwait(false);
                    }

                    SetDownloading(item, downloader.Source);

                    try
                    {
                        var progress = new Progress<DownloadProgress>(value => UpdateProgress(item, value));
                        var result = await downloader
                            .DownloadAsync(context, progress, item.Cancellation.Token)
                            .ConfigureAwait(false);

                        if (item.Cancellation.IsCancellationRequested)
                        {
                            SetStatus(item, DownloadStatus.Cancelled, null, _loc.Get("Msg_Cancelled"));
                            return;
                        }

                        await CompleteAsync(item, context, downloader.Source, result).ConfigureAwait(false);
                        return;
                    }
                    catch (OperationCanceledException)
                    {
                        SetStatus(item, DownloadStatus.Cancelled, null, _loc.Get("Msg_Cancelled"));
                        return;
                    }
                    catch (ModDownloadException ex)
                    {
                        lastError = ex;
                        if (ex.Kind == DownloadFailureKind.LoginRequired)
                        {
                            sawLoginRequired = true;
                        }
                        else if (ex.Kind == DownloadFailureKind.GameNotOwned)
                        {
                            sawGameNotOwned = true;
                        }

                        _log.Warn($"Загрузка {item.Id} через {downloader.Source}: {ex.Message}");
                        SetStatus(item, item.Status, downloader.Source, ex.Message);
                    }
                    catch (Exception ex)
                    {
                        lastError = Classify(ex);
                        _log.Error($"Загрузка {item.Id} через {downloader.Source}", ex);
                        SetStatus(item, item.Status, downloader.Source, lastError.Message);
                    }
                }

                if (sawLoginRequired)
                {
                    item.IsLoginRequired = true;
                    _presets.RecordDownloadOutcome(item.AppId, success: false, DownloadFailureKind.LoginRequired);
                    SetStatus(item, DownloadStatus.WaitingForLogin, null, _loc.Get("Err_LoginRequired"));
                    return;
                }

                if (sawGameNotOwned)
                {
                    item.IsGameNotOwned = true;
                    _presets.RecordDownloadOutcome(item.AppId, success: false, DownloadFailureKind.GameNotOwned);
                    SetStatus(item, DownloadStatus.GameNotOwned, null, _loc.Get("Err_GameNotOwned"));
                    return;
                }

                if (lastError is not null && !IsRetryable(lastError.Kind))
                {
                    break;
                }
            }

            SetTerminalError(item, lastError);
        }
        catch (OperationCanceledException)
        {
            SetStatus(item, DownloadStatus.Cancelled, null, _loc.Get("Msg_Cancelled"));
        }
        catch (Exception ex)
        {
            _log.Error($"Необработанная ошибка загрузки {item.Id}", ex);
            SetTerminalError(item, Classify(ex));
        }
        finally
        {
            item.IsRunning = false;
            lock (_queueLock)
            {
                _running = Math.Max(0, _running - 1);
                PumpLocked();
            }

            RaiseState();
        }
    }

    private DownloadContext BuildContext(DownloadJobItem item)
    {
        var details = item.Details;
        var appId = details.AppId != 0 ? details.AppId : item.AppId;
        if (details.AppId == 0)
        {
            details.AppId = appId;
        }

        var profile = _settings.GetOrCreateProfile(appId, item.GameName);
        _settings.Save();

        var staging = Path.Combine(_paths.StagingDirectory, details.Id.ToString());
        var history = _history.Find(details.Id);

        string finalDirectory;
        if (!profile.MoveAfterDownload)
        {
            finalDirectory = staging;
        }
        else if (history is not null && !string.IsNullOrWhiteSpace(history.DestinationPath))
        {
            finalDirectory = history.DestinationPath;
        }
        else
        {
            var folderName = profile.FolderNaming == FolderNamingMode.ModId
                ? details.Id.ToString()
                : FileSystemHelpers.SanitizeFolderName(details.Title);
            var candidate = Path.Combine(profile.DestinationFolder, folderName);
            if (Directory.Exists(candidate))
            {
                candidate = Path.Combine(profile.DestinationFolder, $"{folderName} [{details.Id}]");
            }

            finalDirectory = candidate;
        }

        var root = Path.GetPathRoot(Path.GetFullPath(finalDirectory));
        if (!string.IsNullOrWhiteSpace(root))
        {
            try
            {
                Directory.CreateDirectory(profile.DestinationFolder);
            }
            catch (Exception ex)
            {
                _log.Warn("Не удалось создать папку профиля игры: " + ex.Message);
            }
        }

        return new DownloadContext
        {
            Details = details,
            AppId = appId,
            Profile = profile,
            Settings = _settings.Settings,
            WorkDirectory = staging,
            StagingDirectory = staging,
            FinalDirectory = finalDirectory,
            IsUpdate = history is not null,
            PauseGate = item.PauseGate
        };
    }

    private IReadOnlyList<IModDownloader> BuildChain(DownloadContext context)
    {
        var chain = new List<IModDownloader>();
        void Add(DownloadSource source)
        {
            if (_downloaders.TryGetValue(source, out var downloader))
            {
                chain.Add(downloader);
            }
        }

        switch (_settings.Settings.DownloadEngine)
        {
            case DownloadEngine.SteamKit:
                Add(DownloadSource.SteamKit);
                break;
            case DownloadEngine.SteamCmd:
                Add(DownloadSource.SteamCmd);
                break;
            case DownloadEngine.DirectUrl:
                Add(DownloadSource.DirectUrl);
                break;
            default:
                Add(DownloadSource.SteamKit);
                Add(DownloadSource.SteamCmd);
                if (!string.IsNullOrWhiteSpace(context.Details.FileUrl))
                {
                    Add(DownloadSource.DirectUrl);
                }
                Add(DownloadSource.Mirror);
                break;
        }

        return chain;
    }

    private async Task CompleteAsync(
        DownloadJobItem item,
        DownloadContext context,
        DownloadSource source,
        DownloadResult result)
    {
        CleanupStaging(context.StagingDirectory);

        var destination = context.FinalDirectory;
        if (!string.Equals(
                Path.GetFullPath(context.StagingDirectory),
                Path.GetFullPath(destination),
                StringComparison.OrdinalIgnoreCase))
        {
            var pzMods = Path.Combine(context.StagingDirectory, "mods");
            if (context.AppId == 108600 && Directory.Exists(pzMods) && Directory.EnumerateDirectories(pzMods).Any())
            {
                // Совместимость с логикой downloade.py для Project Zomboid (108600):
                // вложенные подмоды из папки "mods" перемещаются непосредственно в папку модов игры.
                Directory.CreateDirectory(context.Profile.DestinationFolder);
                foreach (var subDir in Directory.EnumerateDirectories(pzMods))
                {
                    var subName = FileSystemHelpers.SanitizeFolderName(Path.GetFileName(subDir));
                    var target = Path.Combine(context.Profile.DestinationFolder, subName);
                    FileSystemHelpers.MoveDirectoryContents(subDir, target);
                }
                destination = context.Profile.DestinationFolder;
            }
            else
            {
                // Чистое обновление: удаляем старую версию мода перед копированием новой,
                // чтобы исключить конфликты устаревших dll/файлов.
                if (context.IsUpdate && Directory.Exists(destination))
                {
                    try
                    {
                        Directory.Delete(destination, true);
                    }
                    catch (Exception ex)
                    {
                        _log.Warn($"Чистая переустановка мода ({destination}): {ex.Message}");
                    }
                }

                Directory.CreateDirectory(destination);
                FileSystemHelpers.MoveDirectoryContents(context.StagingDirectory, destination);
            }

            // Если игра Paradox (Stellaris, HOI4, CK3), генерируем дескриптор .mod для лаунчера
            if (_presets.IsParadoxGame(context.AppId))
            {
                var folderName = Path.GetFileName(destination);
                _presets.EnsureParadoxDescriptor(destination, folderName, item.Title, item.Id);
            }

            // Если игра распаковывает GMA контейнеры (Garry's Mod и подобные)
            var preset = _presets.GetPreset(context.AppId);
            if (preset?.UnpackGma == true || context.AppId == 4000)
            {
                GmaExtractor.TryExtractAllInDirectory(destination);
            }
        }

        // Проверка целостности: каталог не пуст, размер соответствует ожидаемому из Workshop.
        var integrityWarning = VerifyIntegrity(item, context, result);

        _presets.RecordDownloadOutcome(item.AppId, success: true, null);

        var bytes = result.Bytes > 0 ? result.Bytes : DirectorySize(destination);
        _history.Upsert(new HistoryEntry
        {
            PublishedFileId = item.Id,
            AppId = item.AppId,
            GameName = item.GameName,
            Title = item.Title,
            ManifestId = result.ManifestId != 0 ? result.ManifestId : item.Details.ManifestId,
            FileSize = bytes,
            DownloadedAtUtc = DateTime.UtcNow,
            DestinationPath = destination,
            Source = source.ToString(),
            PreviewUrl = item.PreviewUrl
        });

        await _dispatcher.InvokeAsync(() =>
        {
            item.ManifestId = result.ManifestId;
            item.BytesReceived = bytes;
            item.TotalBytes = Math.Max(bytes, item.TotalBytes);
            item.Progress = 100;
            item.DestinationPath = destination;
            item.Speed = 0;
            item.StageKey = "done";
            item.StageText = _loc.Get("Stage_Done");
            item.Status = DownloadStatus.Completed;
            item.StatusText = _loc.Get("Status_Completed");
            item.Message = string.Empty;
            OnPropertyChanged(nameof(CompletedCount));
            RefreshAggregate();
        });

        _log.Info($"Мод {item.Id} загружен в {destination} ({FileSystemHelpers.FormatBytes(bytes)}), канал {source}.");
        if (integrityWarning is not null)
        {
            _log.Warn(integrityWarning);
        }
    }

    /// <summary>
    /// Проверка целостности после загрузки: каталог не пуст и суммарный размер
    /// файлов согласуется с размером, заявленным Workshop (если он известен).
    /// </summary>
    private string? VerifyIntegrity(DownloadJobItem item, DownloadContext context, DownloadResult result)
    {
        try
        {
            var destination = context.FinalDirectory;
            if (!Directory.Exists(destination) || !Directory.EnumerateFileSystemEntries(destination).Any())
            {
                return $"Проверка целостности: папка мода {item.Id} пуста или отсутствует ({destination}).";
            }

            var actual = DirectorySize(destination);
            var expected = result.Bytes > 0 ? result.Bytes : item.Details.FileSize;
            if (expected > 0 && actual > 0)
            {
                var ratio = (double)actual / expected;
                if (ratio < 0.90)
                {
                    return $"Проверка целостности: мод {item.Id} скачан не полностью — получено {FileSystemHelpers.FormatBytes(actual)} из {FileSystemHelpers.FormatBytes(expected)}.";
                }
            }

            _log.Info($"Проверка целостности: мод {item.Id} в порядке ({FileSystemHelpers.FormatBytes(actual)}).");
            return null;
        }
        catch (Exception ex)
        {
            return $"Проверка целостности: не удалось проверить мод {item.Id}: {ex.Message}";
        }
    }

    private void UpdateProgress(DownloadJobItem item, DownloadProgress value)
    {
        var now = DateTime.UtcNow;
        if (now - item.LastUiUpdate < TimeSpan.FromMilliseconds(180))
        {
            return;
        }

        item.LastUiUpdate = now;
        _dispatcher.BeginInvoke(() =>
        {
            var previous = item.BytesReceived;
            if (value.TotalBytes > 0)
            {
                item.TotalBytes = value.TotalBytes;
            }
            else if (item.TotalBytes == 0 && item.Details.FileSize > 0)
            {
                item.TotalBytes = item.Details.FileSize;
            }

            item.BytesReceived = value.BytesReceived;
            item.Progress = item.TotalBytes > 0
                ? Math.Clamp(value.BytesReceived * 100.0 / item.TotalBytes, 0, 100)
                : item.Progress;

            if (!item.IsFinished && item.Status != DownloadStatus.Paused)
            {
                item.Status = DownloadStatus.Downloading;
                item.StatusText = _loc.Get("Status_Downloading");
            }

            if (!string.IsNullOrEmpty(value.Stage) && item.StageKey != value.Stage)
            {
                item.StageKey = value.Stage;
                item.StageText = _loc.Get(StageKey(value.Stage));
            }

            var delta = value.BytesReceived - previous;
            item.Speed = delta > 0 ? delta / 0.18 : 0;
            RefreshAggregate(raiseEvent: false);
        });
    }

    private void SetDownloading(DownloadJobItem item, DownloadSource source)
    {
        _dispatcher.BeginInvoke(() =>
        {
            item.Source = source;
            item.Status = DownloadStatus.Downloading;
            item.StatusText = _loc.Get("Status_Downloading");
            item.Message = string.Empty;
            item.StageKey = "download";
            item.StageText = _loc.Get("Stage_Download");
            RefreshAggregate();
        });
    }

    private void SetStatus(DownloadJobItem item, DownloadStatus status, DownloadSource? source, string? message)
    {
        void Apply()
        {
            item.Status = status;
            item.StatusText = _loc.Get(StatusKey(status));
            if (source.HasValue)
            {
                item.Source = source;
            }

            if (!string.IsNullOrWhiteSpace(message))
            {
                item.Message = message;
            }

            if (status is DownloadStatus.Paused or DownloadStatus.WaitingForLogin)
            {
                item.IsPaused = status == DownloadStatus.Paused;
            }

            if (status != DownloadStatus.Downloading)
            {
                item.Speed = 0;
            }

            OnPropertyChanged(nameof(CompletedCount));
            OnPropertyChanged(nameof(WaitingForLoginCount));
            RefreshAggregate();
        }

        if (_dispatcher.CheckAccess())
        {
            Apply();
        }
        else
        {
            _dispatcher.BeginInvoke(Apply);
        }
    }

    private void SetTerminalError(DownloadJobItem item, ModDownloadException? error)
    {
        var kind = error?.Kind ?? DownloadFailureKind.Unknown;
        var status = kind switch
        {
            DownloadFailureKind.LoginRequired => DownloadStatus.WaitingForLogin,
            DownloadFailureKind.GameNotOwned => DownloadStatus.GameNotOwned,
            DownloadFailureKind.Banned => DownloadStatus.Banned,
            DownloadFailureKind.NotFound => DownloadStatus.NotFound,
            DownloadFailureKind.DiskFull => DownloadStatus.DiskFull,
            DownloadFailureKind.Cancelled => DownloadStatus.Cancelled,
            _ => DownloadStatus.Failed
        };

        item.IsLoginRequired = status == DownloadStatus.WaitingForLogin;
        item.IsGameNotOwned = status == DownloadStatus.GameNotOwned;

        var message = error?.Message;
        if (string.IsNullOrWhiteSpace(message))
        {
            message = _loc.Get(kind == DownloadFailureKind.Transient ? "Err_Network" : "Err_DownloadFailed");
        }

        SetStatus(item, status, null, message);
    }

    private static bool IsRetryable(DownloadFailureKind kind)
        => kind is DownloadFailureKind.Transient or DownloadFailureKind.Unknown or DownloadFailureKind.InvalidContent;

    private static ModDownloadException Classify(Exception ex)
    {
        if (ex is ModDownloadException downloadException)
        {
            return downloadException;
        }

        if (ex is OperationCanceledException)
        {
            return new ModDownloadException(DownloadFailureKind.Cancelled, "Загрузка отменена.", ex);
        }

        if (FileSystemHelpers.IsDiskFull(ex))
        {
            return new ModDownloadException(DownloadFailureKind.DiskFull, "Недостаточно места на диске.", ex);
        }

        if (ex is TimeoutException or TaskCanceledException or HttpRequestException or IOException)
        {
            return new ModDownloadException(DownloadFailureKind.Transient, "Сетевая ошибка или обрыв соединения: " + ex.Message, ex);
        }

        return new ModDownloadException(DownloadFailureKind.Unknown, ex.Message, ex);
    }

    private static bool HasEnoughDiskSpace(DownloadContext context)
    {
        try
        {
            if (context.Details.FileSize <= 0)
            {
                return true;
            }

            var root = Path.GetPathRoot(Path.GetFullPath(context.FinalDirectory));
            if (string.IsNullOrWhiteSpace(root))
            {
                return true;
            }

            var drive = new DriveInfo(root);
            return drive.AvailableFreeSpace > context.Details.FileSize + 32L * 1024 * 1024;
        }
        catch
        {
            return true;
        }
    }

    private static void CleanupStaging(string staging)
    {
        try
        {
            if (!Directory.Exists(staging))
            {
                return;
            }

            var install = Path.Combine(staging, ".steamcmd");
            if (Directory.Exists(install))
            {
                FileSystemHelpers.TryDeleteDirectory(install);
            }

            foreach (var file in Directory.EnumerateFiles(staging, "*.swbpart", SearchOption.AllDirectories).ToArray())
            {
                try
                {
                    File.Delete(file);
                }
                catch
                {
                    // Оставим до следующей попытки.
                }
            }

            foreach (var file in Directory.EnumerateFiles(staging, "*.swbstate", SearchOption.AllDirectories).ToArray())
            {
                try
                {
                    File.Delete(file);
                }
                catch
                {
                    // Оставим до следующей попытки.
                }
            }
        }
        catch
        {
            // Очистка не должна мешать завершению загрузки.
        }
    }

    private static long DirectorySize(string path)
    {
        try
        {
            if (!Directory.Exists(path))
            {
                return 0;
            }

            return Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                .Sum(file =>
                {
                    try
                    {
                        return new FileInfo(file).Length;
                    }
                    catch
                    {
                        return 0L;
                    }
                });
        }
        catch
        {
            return 0;
        }
    }

    private void RefreshAggregate(bool raiseEvent = true)
    {
        var relevant = Items.Where(x => x.Status is DownloadStatus.Downloading or DownloadStatus.Verifying
            or DownloadStatus.Paused or DownloadStatus.Queued).ToList();

        var totalBytes = relevant.Where(x => x.TotalBytes > 0).Sum(x => x.TotalBytes);
        var receivedBytes = relevant.Sum(x => Math.Min(x.BytesReceived, x.TotalBytes > 0 ? x.TotalBytes : x.BytesReceived));
        OverallProgress = totalBytes > 0
            ? Math.Clamp(receivedBytes * 100.0 / totalBytes, 0, 100)
            : relevant.Count > 0
                ? relevant.Average(x => x.Progress)
                : 0;

        ActiveCount = Items.Count(x => x.Status is DownloadStatus.Downloading or DownloadStatus.Verifying);
        QueuedCount = Items.Count(x => x.Status == DownloadStatus.Queued);
        HasActive = Items.Any(x => !x.IsFinished);
        OnPropertyChanged(nameof(CompletedCount));
        OnPropertyChanged(nameof(WaitingForLoginCount));

        if (raiseEvent)
        {
            StateChanged?.Invoke();
        }
    }

    private void RaiseState()
    {
        if (_dispatcher.CheckAccess())
        {
            RefreshAggregate();
        }
        else
        {
            _dispatcher.BeginInvoke(() => RefreshAggregate());
        }
    }

    private static string StatusKey(DownloadStatus status) => status switch
    {
        DownloadStatus.Queued => "Status_Queued",
        DownloadStatus.Downloading => "Status_Downloading",
        DownloadStatus.Verifying => "Status_Verifying",
        DownloadStatus.Paused => "Status_Paused",
        DownloadStatus.WaitingForLogin => "Status_WaitingForLogin",
        DownloadStatus.Completed => "Status_Completed",
        DownloadStatus.Failed => "Status_Failed",
        DownloadStatus.Cancelled => "Status_Cancelled",
        DownloadStatus.GameNotOwned => "Status_GameNotOwned",
        DownloadStatus.Banned => "Status_Banned",
        DownloadStatus.NotFound => "Status_NotFound",
        DownloadStatus.DiskFull => "Status_DiskFull",
        _ => "Status_Queued"
    };

    private static string StageKey(string stage) => stage switch
    {
        "download" => "Stage_Download",
        "verify" => "Stage_Verify",
        "steamcmd" => "Stage_SteamCmd",
        "done" => "Stage_Done",
        _ => "Stage_Queued"
    };
}
