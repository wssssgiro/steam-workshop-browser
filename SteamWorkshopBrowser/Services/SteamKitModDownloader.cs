using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using SteamKit2;
using SteamKit2.CDN;
using SteamWorkshopBrowser.Helpers;
using SteamWorkshopBrowser.Models;

namespace SteamWorkshopBrowser.Services;

/// <summary>
/// Основной канал: анонимный (или пользовательский) SteamKit2.
/// Получает manifest request code, ключ depot, манифест и чанки с CDN.
/// Поддерживает докачку по чанкам и SHA-1 проверку файлов.
/// </summary>
public sealed class SteamKitModDownloader : IModDownloader
{
    private const int ManifestAttempts = 6;
    private const int ChunkAttempts = 4;

    private readonly SteamKitSession _session;
    private readonly LogService _log;

    public SteamKitModDownloader(SteamKitSession session, LogService log)
    {
        _session = session;
        _log = log;
    }

    public DownloadSource Source => DownloadSource.SteamKit;

    public async Task<DownloadResult> DownloadAsync(
        DownloadContext context,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        var details = context.Details;
        var appId = details.AppId != 0 ? details.AppId : context.AppId;
        if (appId == 0)
        {
            throw new ModDownloadException(DownloadFailureKind.NotFound, "Не удалось определить AppID мода.");
        }

        if (details.Banned)
        {
            throw new ModDownloadException(DownloadFailureKind.Banned, "Мод забанен или скрыт модерацией Steam.");
        }

        if (details.ManifestId == 0)
        {
            throw new ModDownloadException(
                _session.IsLoggedIn ? DownloadFailureKind.NotFound : DownloadFailureKind.LoginRequired,
                "У мода нет доступного манифеста. Вероятно, нужен вход в Steam или мод удалён.");
        }

        var connection = await _session.GetConnectionForDownloadAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new ModDownloadException(DownloadFailureKind.LoginRequired, "Не удалось подключиться к Steam.");

        var anonymous = !connection.IsLoggedOn || connection.IsAnonymous;
        var depotId = await connection.GetWorkshopDepotAsync(appId, cancellationToken).ConfigureAwait(false);
        _log.Debug($"SteamKit: мод {details.Id}, app {appId}, depot {depotId}, manifest {details.ManifestId}.");

        ulong requestCode;
        try
        {
            requestCode = await connection
                .GetManifestRequestCodeAsync(depotId, appId, details.ManifestId, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw MapSteamException(ex, anonymous, "Steam не выдал код доступа к манифесту");
        }

        SteamApps.DepotKeyCallback depotKey;
        try
        {
            depotKey = await connection.GetDepotKeyAsync(depotId, appId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw MapSteamException(ex, anonymous, "Steam не выдал ключ depot");
        }

        if (depotKey.Result != EResult.OK || depotKey.DepotKey is not { Length: > 0 })
        {
            throw MapAuthResult(depotKey.Result, anonymous, "Steam не выдал ключ depot");
        }

        var servers = await connection.GetServersAsync(appId, cancellationToken).ConfigureAwait(false);
        if (servers.Count == 0)
        {
            throw new ModDownloadException(DownloadFailureKind.Transient, "Steam не вернул список CDN-серверов.");
        }

        SteamKit2.CDN.Client.RequestTimeout = TimeSpan.FromSeconds(45);
        SteamKit2.CDN.Client.ResponseBodyTimeout = TimeSpan.FromSeconds(120);
        using var cdn = new SteamKit2.CDN.Client(connection.Client);

        // CDN-токен требуется не всем приложениям, поэтому запрашиваем его лениво
        // и кэшируем по хосту. Отказ в токене не блокирует загрузку.
        var cdnTokens = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        async Task<string?> GetCdnTokenAsync(Server server)
        {
            if (string.IsNullOrEmpty(server.Host))
            {
                return null;
            }

            if (cdnTokens.TryGetValue(server.Host, out var cachedToken))
            {
                return cachedToken;
            }

            string? token = null;
            try
            {
                var auth = await connection
                    .GetCdnAuthTokenAsync(appId, depotId, server.Host, cancellationToken)
                    .ConfigureAwait(false);
                if (auth is { Result: EResult.OK, Token.Length: > 0 })
                {
                    token = auth.Token;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log.Debug($"SteamKit: CDN-токен для {server.Host} недоступен: {ex.Message}");
            }

            cdnTokens[server.Host] = token;
            return token;
        }

        var manifest = await DownloadManifestAsync(
            cdn,
            depotId,
            details.ManifestId,
            requestCode,
            depotKey.DepotKey,
            servers,
            GetCdnTokenAsync,
            cancellationToken)
            .ConfigureAwait(false);

        Directory.CreateDirectory(context.StagingDirectory);

        var total = (long)manifest.TotalUncompressedSize;
        if (total <= 0)
        {
            total = details.FileSize;
        }

        var files = (manifest.Files ?? new List<DepotManifest.FileData>())
            .Where(f => !f.Flags.HasFlag(EDepotFileFlag.Directory))
            .Where(f => string.IsNullOrEmpty(f.LinkTarget))
            .ToList();

        long completedBytes = 0;
        var lastReport = DateTime.UtcNow;

        void Report(long bytes, string stage, bool force = false)
        {
            var now = DateTime.UtcNow;
            if (!force && now - lastReport < TimeSpan.FromMilliseconds(120))
            {
                return;
            }

            lastReport = now;
            progress?.Report(new DownloadProgress
            {
                BytesReceived = bytes,
                TotalBytes = total > 0 ? total : bytes,
                Stage = stage
            });
        }

        Report(completedBytes, "download", true);

        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (context.PauseGate is not null)
            {
                await context.PauseGate.WaitIfPausedAsync(cancellationToken).ConfigureAwait(false);
            }

            if (string.IsNullOrWhiteSpace(file.FileName))
            {
                continue;
            }

            string destination;
            try
            {
                destination = FileSystemHelpers.SafeCombine(context.StagingDirectory, file.FileName);
            }
            catch (InvalidDataException ex)
            {
                throw new ModDownloadException(DownloadFailureKind.InvalidContent, ex.Message, ex);
            }

            var fileSize = (long)file.TotalSize;
            var verifyExpected = file.FileHash is { Length: > 0 };

            if (File.Exists(destination))
            {
                if (!verifyExpected || await VerifyFileAsync(destination, file.FileHash, cancellationToken).ConfigureAwait(false))
                {
                    completedBytes += fileSize;
                    Report(completedBytes, "download", true);
                    continue;
                }

                TryDeleteFile(destination);
            }

            try
            {
                await DownloadFileAsync(
                    cdn,
                    depotId,
                    depotKey.DepotKey,
                    file,
                    destination,
                    context,
                    servers,
                    GetCdnTokenAsync,
                    completedBefore: completedBytes,
                    report: Report,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (ModDownloadException)
            {
                throw;
            }
            catch (Exception ex) when (FileSystemHelpers.IsDiskFull(ex))
            {
                throw new ModDownloadException(DownloadFailureKind.DiskFull, "Недостаточно места на диске.", ex);
            }
            catch (Exception ex)
            {
                throw new ModDownloadException(
                    DownloadFailureKind.Transient,
                    $"Не удалось скачать файл «{Path.GetFileName(destination)}»: {ex.Message}",
                    ex);
            }

            completedBytes += fileSize;
            Report(completedBytes, "download", true);
        }

        Report(completedBytes, "verify", true);

        _log.Info($"SteamKit: мод {details.Id} загружен ({FileSystemHelpers.FormatBytes(completedBytes)}).");

        return new DownloadResult
        {
            Success = true,
            ManifestId = manifest.ManifestGID,
            Bytes = completedBytes,
            Source = DownloadSource.SteamKit,
            DestinationPath = context.StagingDirectory
        };
    }

    private async Task DownloadFileAsync(
        SteamKit2.CDN.Client cdn,
        uint depotId,
        byte[] depotKey,
        DepotManifest.FileData file,
        string destination,
        DownloadContext context,
        IReadOnlyList<Server> servers,
        Func<Server, Task<string?>> getCdnToken,
        long completedBefore,
        Action<long, string, bool> report,
        CancellationToken cancellationToken)
    {
        var partPath = destination + ".swbpart";
        var statePath = destination + ".swbstate";
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);

        var completed = LoadState(statePath, partPath, file.Chunks.Count);

        if (completed.Count == 0)
        {
            // Состояния докачки нет: неполный файл от прошлого запуска уже не нужен
            // и только испортил бы итоговый размер.
            TryDeleteFile(partPath);
            TryDeleteFile(statePath);
        }

        if (file.Chunks.Count == 0)
        {
            TryDeleteFile(partPath);
            TryDeleteFile(statePath);
            await using (File.Create(destination)) { }
            return;
        }

        var maxChunk = file.Chunks.Max(c => (int)c.UncompressedLength);
        var buffer = new byte[Math.Max(1, maxChunk)];
        var chunkProgressBase = completedBefore + completed.Sum(i => (long)file.Chunks[i].UncompressedLength);

        await using var stream = new FileStream(
            partPath,
            FileMode.OpenOrCreate,
            FileAccess.Write,
            FileShare.Read,
            128 * 1024,
            FileOptions.Asynchronous);

        foreach (var (chunk, index) in file.Chunks.Select((c, i) => (c, i)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (context.PauseGate is not null)
            {
                await context.PauseGate.WaitIfPausedAsync(cancellationToken).ConfigureAwait(false);
            }

            if (completed.Contains(index))
            {
                continue;
            }

            Exception? last = null;
            var written = 0;
            for (var attempt = 0; attempt < ChunkAttempts; attempt++)
            {
                var server = servers[(attempt + index) % servers.Count];
                try
                {
                    var authToken = await getCdnToken(server).ConfigureAwait(false);
                    written = await cdn.DownloadDepotChunkAsync(
                        depotId,
                        chunk,
                        server,
                        buffer,
                        depotKey,
                        null,
                        authToken).ConfigureAwait(false);
                    last = null;
                    break;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    last = ex;
                    _log.Debug($"SteamKit: чанк {index} файла {file.FileName} не скачался с {server.Host}: {ex.Message}");
                    await Task.Delay(TimeSpan.FromMilliseconds(350 * (attempt + 1)), cancellationToken)
                        .ConfigureAwait(false);
                }
            }

            if (last is not null)
            {
                throw last;
            }

            if (written <= 0 && chunk.UncompressedLength > 0)
            {
                throw new InvalidDataException("CDN вернул пустой чанк.");
            }

            stream.Position = (long)chunk.Offset;
            await stream.WriteAsync(buffer.AsMemory(0, written), cancellationToken).ConfigureAwait(false);
            completed.Add(index);
            SaveState(statePath, completed);

            chunkProgressBase += chunk.UncompressedLength;
            report(chunkProgressBase, "download", false);
        }

        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        stream.Close();

        if ((long)file.TotalSize != new FileInfo(partPath).Length)
        {
            TryDeleteFile(partPath);
            TryDeleteFile(statePath);
            throw new InvalidDataException("Размер файла не совпал с манифестом.");
        }

        if (file.FileHash is { Length: > 0 } &&
            !await VerifyFileAsync(partPath, file.FileHash, cancellationToken).ConfigureAwait(false))
        {
            TryDeleteFile(partPath);
            TryDeleteFile(statePath);
            throw new InvalidDataException("SHA-1 файла не совпал с манифестом.");
        }

        TryDeleteFile(destination);
        File.Move(partPath, destination, true);
        TryDeleteFile(statePath);
    }

    private async Task<DepotManifest> DownloadManifestAsync(
        SteamKit2.CDN.Client cdn,
        uint depotId,
        ulong manifestId,
        ulong requestCode,
        byte[] depotKey,
        IReadOnlyList<Server> servers,
        Func<Server, Task<string?>> getCdnToken,
        CancellationToken cancellationToken)
    {
        Exception? last = null;
        for (var attempt = 0; attempt < ManifestAttempts; attempt++)
        {
            var server = servers[attempt % servers.Count];
            try
            {
                var authToken = await getCdnToken(server).ConfigureAwait(false);
                var manifest = await cdn.DownloadManifestAsync(
                    depotId,
                    manifestId,
                    requestCode,
                    server,
                    depotKey,
                    null,
                    authToken).ConfigureAwait(false);

                if (manifest.Files is null || manifest.Files.Count == 0)
                {
                    throw new InvalidDataException("Манифест не содержит файлов.");
                }

                return manifest;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                last = ex;
                _log.Debug($"SteamKit: манифест не скачался с {server.Host}: {ex.Message}");
                await Task.Delay(TimeSpan.FromMilliseconds(500 * (attempt + 1)), cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        throw new ModDownloadException(
            ClassifyManifestFailure(last),
            "Не удалось скачать манифест мода ни с одного CDN-сервера.",
            last);
    }

    /// <summary>
    /// Сетевой сбой CDN не означает, что нужен вход: такую загрузку достаточно повторить.
    /// </summary>
    private DownloadFailureKind ClassifyManifestFailure(Exception? error)
    {
        if (error is SteamKitWebRequestException web)
        {
            if (web.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                return _session.IsLoggedIn ? DownloadFailureKind.Transient : DownloadFailureKind.LoginRequired;
            }

            return DownloadFailureKind.Transient;
        }

        if (error is HttpRequestException or System.Net.Sockets.SocketException or IOException
            or InvalidDataException or TimeoutException or TaskCanceledException)
        {
            return DownloadFailureKind.Transient;
        }

        return _session.IsLoggedIn ? DownloadFailureKind.Transient : DownloadFailureKind.LoginRequired;
    }

    private static async Task<bool> VerifyFileAsync(string path, byte[] expected, CancellationToken cancellationToken)
    {
        if (expected.Length == 0)
        {
            return true;
        }

        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var actual = await SHA1.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    private static HashSet<int> LoadState(string statePath, string partPath, int chunkCount)
    {
        try
        {
            if (!File.Exists(statePath) || !File.Exists(partPath))
            {
                return new HashSet<int>();
            }

            var json = File.ReadAllText(statePath);
            var state = JsonSerializer.Deserialize<PartialState>(json);
            if (state?.Completed is null)
            {
                return new HashSet<int>();
            }

            return state.Completed.Where(i => i >= 0 && i < chunkCount).ToHashSet();
        }
        catch
        {
            return new HashSet<int>();
        }
    }

    private static void SaveState(string statePath, HashSet<int> completed)
    {
        try
        {
            var json = JsonSerializer.Serialize(new PartialState { Completed = completed.OrderBy(x => x).ToList() });
            File.WriteAllText(statePath, json);
        }
        catch
        {
            // Состояние докачки не критично: при сбое чанки будут скачаны заново.
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
        }
        catch
        {
            // Не мешаем основной ошибке.
        }
    }

    private static ModDownloadException MapSteamException(Exception ex, bool anonymous, string message)
    {
        if (ex is SteamConnectionException connectionException)
        {
            return MapAuthResult(connectionException.Result, anonymous, message);
        }

        if (ex is OperationCanceledException)
        {
            throw ex;
        }

        if (ex is SteamKit2.AsyncJobFailedException)
        {
            return new ModDownloadException(
                anonymous ? DownloadFailureKind.LoginRequired : DownloadFailureKind.Transient,
                message + ": " + ex.Message,
                ex);
        }

        if (ex is TimeoutException or TaskCanceledException)
        {
            return new ModDownloadException(DownloadFailureKind.Transient, message + ": превышено время ожидания.", ex);
        }

        return new ModDownloadException(
            anonymous ? DownloadFailureKind.LoginRequired : DownloadFailureKind.Transient,
            message + ": " + ex.Message,
            ex);
    }

    private static ModDownloadException MapAuthResult(EResult result, bool anonymous, string message)
    {
        var kind = result switch
        {
            EResult.OK => DownloadFailureKind.Unknown,
            EResult.AccessDenied or EResult.NotLoggedOn or EResult.InvalidPassword or EResult.Expired
                or EResult.Revoked => anonymous ? DownloadFailureKind.LoginRequired : DownloadFailureKind.GameNotOwned,
            EResult.Banned or EResult.AccountDisabled => DownloadFailureKind.Banned,
            EResult.FileNotFound => DownloadFailureKind.NotFound,
            EResult.Timeout or EResult.NoConnection or EResult.Busy or EResult.TryAnotherCM
                or EResult.ServiceUnavailable or EResult.RemoteCallFailed => DownloadFailureKind.Transient,
            _ => anonymous ? DownloadFailureKind.LoginRequired : DownloadFailureKind.Unknown
        };

        return new ModDownloadException(kind, $"{message} ({result}).");
    }

    private sealed class PartialState
    {
        public List<int> Completed { get; set; } = new();
    }
}
