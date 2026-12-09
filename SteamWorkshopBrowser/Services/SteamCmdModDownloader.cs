using System.Globalization;
using SteamWorkshopBrowser.Helpers;
using SteamWorkshopBrowser.Models;

namespace SteamWorkshopBrowser.Services;

/// <summary>
/// Резервный канал через официальный SteamCMD (анонимный вход).
/// SteamCMD не умеет докачивать по чанкам так же гибко, но умеет `validate`.
/// </summary>
public sealed class SteamCmdModDownloader : IModDownloader
{
    private readonly SteamCmdManager _manager;
    private readonly AppPaths _paths;
    private readonly SettingsService _settings;
    private readonly LogService _log;

    public SteamCmdModDownloader(
        SteamCmdManager manager,
        AppPaths paths,
        SettingsService settings,
        LogService log)
    {
        _manager = manager;
        _paths = paths;
        _settings = settings;
        _log = log;
    }

    public DownloadSource Source => DownloadSource.SteamCmd;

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

        var steamCmd = await _manager
            .EnsureAvailableAsync(_settings.Settings.SteamCmdPath, cancellationToken)
            .ConfigureAwait(false);

        var installDirectory = Path.Combine(context.StagingDirectory, ".steamcmd");
        Directory.CreateDirectory(installDirectory);
        Directory.CreateDirectory(context.StagingDirectory);

        var parseState = new SteamCmdParseState();

        progress?.Report(new DownloadProgress
        {
            BytesReceived = 0,
            TotalBytes = details.FileSize,
            Stage = "steamcmd"
        });

        var exitCode = await _manager.RunAsync(
            steamCmd,
            new[]
            {
                "+force_install_dir", installDirectory,
                "+login", "anonymous",
                "+workshop_download_item", appId.ToString(CultureInfo.InvariantCulture),
                details.Id.ToString(CultureInfo.InvariantCulture),
                "+quit"
            },
            line => ParseLine(line, details.FileSize, progress, parseState),
            cancellationToken).ConfigureAwait(false);

        var itemDirectory = FindItemDirectory(installDirectory, appId, details.Id)
                            ?? FindItemDirectory(_paths.SteamCmdDirectory, appId, details.Id);

        if (itemDirectory is null || !Directory.EnumerateFileSystemEntries(itemDirectory).Any())
        {
            FileSystemHelpers.TryDeleteDirectory(installDirectory);

            if (parseState.LoginRequired)
            {
                throw new ModDownloadException(
                    DownloadFailureKind.LoginRequired,
                    "SteamCMD не смог скачать мод анонимно. Войдите в Steam и повторите загрузку.");
            }

            if (parseState.GameNotOwned)
            {
                throw new ModDownloadException(
                    DownloadFailureKind.GameNotOwned,
                    "Для этого мода требуется купленная игра или лицензия Steam.");
            }

            var hint = parseState.Errors.Count > 0
                ? string.Join(" ", parseState.Errors.TakeLast(4))
                : "SteamCMD завершился без папки с содержимым.";
            throw new ModDownloadException(
                DownloadFailureKind.Transient,
                $"SteamCMD не скачал мод (код {exitCode}): {hint}");
        }

        try
        {
            FileSystemHelpers.MoveDirectoryContents(itemDirectory, context.StagingDirectory);
        }
        catch (Exception ex) when (FileSystemHelpers.IsDiskFull(ex))
        {
            throw new ModDownloadException(DownloadFailureKind.DiskFull, "Недостаточно места на диске.", ex);
        }
        finally
        {
            FileSystemHelpers.TryDeleteDirectory(installDirectory);
        }

        var size = details.FileSize > 0 ? details.FileSize : DirectorySize(context.StagingDirectory);
        progress?.Report(new DownloadProgress
        {
            BytesReceived = size,
            TotalBytes = size,
            Stage = "verify"
        });

        _log.Info($"SteamCMD: мод {details.Id} скачан ({FileSystemHelpers.FormatBytes(size)}).");

        return new DownloadResult
        {
            Success = true,
            ManifestId = details.ManifestId,
            Bytes = size,
            Source = DownloadSource.SteamCmd,
            DestinationPath = context.StagingDirectory
        };
    }

    private static void ParseLine(
        string line,
        long totalSize,
        IProgress<DownloadProgress>? progress,
        SteamCmdParseState state)
    {
        if (line.Contains("Invalid Password", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("Login Failure", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("FAILED (Account", StringComparison.OrdinalIgnoreCase))
        {
            state.LoginRequired = true;
        }

        if (line.Contains("No subscription", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("does not own", StringComparison.OrdinalIgnoreCase))
        {
            state.GameNotOwned = true;
        }

        if (line.Contains("ERROR!", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("Failed to download", StringComparison.OrdinalIgnoreCase))
        {
            state.Errors.Add(FileSystemHelpers.Shorten(line, 180));
        }

        var progressIndex = line.IndexOf("progress:", StringComparison.OrdinalIgnoreCase);
        if (progressIndex >= 0 && totalSize > 0)
        {
            var value = line[(progressIndex + "progress:".Length)..].Trim().TrimEnd('%');
            if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var percent))
            {
                progress?.Report(new DownloadProgress
                {
                    BytesReceived = (long)(totalSize * Math.Clamp(percent, 0, 100) / 100.0),
                    TotalBytes = totalSize,
                    Stage = "steamcmd"
                });
            }
        }
    }

    private sealed class SteamCmdParseState
    {
        public bool LoginRequired { get; set; }
        public bool GameNotOwned { get; set; }
        public List<string> Errors { get; } = new();
    }

    private static string? FindItemDirectory(string installRoot, uint appId, ulong itemId)
    {
        var expected = Path.Combine(
            installRoot,
            "steamapps",
            "workshop",
            "content",
            appId.ToString(CultureInfo.InvariantCulture),
            itemId.ToString(CultureInfo.InvariantCulture));

        return Directory.Exists(expected) ? expected : null;
    }

    private static long DirectorySize(string path)
    {
        try
        {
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
}
