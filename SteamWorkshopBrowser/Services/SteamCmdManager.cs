using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using SteamWorkshopBrowser.Models;

namespace SteamWorkshopBrowser.Services;

/// <summary>
/// Находит, при необходимости скачивает и запускает SteamCMD.
/// Одновременные запуски сериализуются: SteamCMD не любит параллельные копии.
/// </summary>
public sealed class SteamCmdManager
{
    private const string PrimaryDownloadUrl = "https://steamcdn-a.akamaihd.net/client/installer/steamcmd.zip";
    private const string BackupDownloadUrl = "https://steamcdn-a.akamaihd.net/client/installer/steamcmd_win32.zip";

    private static readonly HttpClient Http = CreateHttpClient();
    private readonly AppPaths _paths;
    private readonly LogService _log;
    private readonly SemaphoreSlim _runLock = new(1, 1);

    public SteamCmdManager(AppPaths paths, LogService log)
    {
        _paths = paths;
        _log = log;
    }

    public string? FindExisting(string? configuredPath)
    {
        var candidates = new List<string?>
        {
            configuredPath,
            Path.Combine(_paths.SteamCmdDirectory, "steamcmd.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam", "steamcmd.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Steam", "steamcmd.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Steam", "steamcmd.exe")
        };

        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        var pathVariable = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var directory in pathVariable.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(directory.Trim(), "steamcmd.exe");
                if (File.Exists(candidate))
                {
                    return Path.GetFullPath(candidate);
                }
            }
            catch
            {
                // Некорректная запись в PATH — пропускаем.
            }
        }

        return null;
    }

    public async Task<string> EnsureAvailableAsync(string? configuredPath, CancellationToken cancellationToken)
    {
        var existing = FindExisting(configuredPath);
        if (existing is not null)
        {
            return existing;
        }

        Directory.CreateDirectory(_paths.SteamCmdDirectory);
        var target = Path.Combine(_paths.SteamCmdDirectory, "steamcmd.exe");
        if (File.Exists(target))
        {
            return target;
        }

        await _runLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (File.Exists(target))
            {
                return target;
            }

            _log.Info("SteamCMD не найден, скачиваем официальный дистрибутив…");
            var zipPath = Path.Combine(_paths.SteamCmdTempDirectory, "steamcmd.zip");
            Directory.CreateDirectory(_paths.SteamCmdTempDirectory);

            await DownloadFileAsync(PrimaryDownloadUrl, zipPath, cancellationToken).ConfigureAwait(false);
            ZipFile.ExtractToDirectory(zipPath, _paths.SteamCmdDirectory, true);
            TryDelete(zipPath);

            if (!File.Exists(target))
            {
                throw new ModDownloadException(
                    DownloadFailureKind.Unknown,
                    "Архив SteamCMD скачан, но steamcmd.exe не найден.");
            }

            _log.Info("SteamCMD установлен: " + target);
            return target;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ModDownloadException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Пробуем резервный адрес.
            try
            {
                var zipPath = Path.Combine(_paths.SteamCmdTempDirectory, "steamcmd-win32.zip");
                await DownloadFileAsync(BackupDownloadUrl, zipPath, cancellationToken).ConfigureAwait(false);
                ZipFile.ExtractToDirectory(zipPath, _paths.SteamCmdDirectory, true);
                TryDelete(zipPath);
                if (File.Exists(target))
                {
                    return target;
                }
            }
            catch
            {
                // Ниже отдаём понятную ошибку.
            }

            throw new ModDownloadException(
                DownloadFailureKind.Transient,
                "Не удалось скачать SteamCMD. Укажите путь к steamcmd.exe в настройках.",
                ex);
        }
        finally
        {
            _runLock.Release();
        }
    }

    public async Task<int> RunAsync(
        string executable,
        IEnumerable<string> arguments,
        Action<string>? onOutput,
        CancellationToken cancellationToken)
    {
        await _runLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = executable,
                WorkingDirectory = Path.GetDirectoryName(executable) ?? _paths.SteamCmdDirectory,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            foreach (var argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            using var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            process.OutputDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                {
                    onOutput?.Invoke(e.Data);
                }
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                {
                    onOutput?.Invoke(e.Data);
                }
            };

            _log.Debug("Запуск SteamCMD: " + string.Join(' ', arguments.Select(QuoteForLog)));
            if (!process.Start())
            {
                throw new ModDownloadException(DownloadFailureKind.Unknown, "Не удалось запустить SteamCMD.");
            }

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(45));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            try
            {
                await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(true);
                    }
                }
                catch
                {
                    // Процесс мог уже завершиться.
                }

                if (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }

                throw new ModDownloadException(DownloadFailureKind.Transient, "SteamCMD не завершился за 45 минут.");
            }

            return process.ExitCode;
        }
        finally
        {
            _runLock.Release();
        }
    }

    private static async Task DownloadFileAsync(string url, string path, CancellationToken cancellationToken)
    {
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var target = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
        await response.Content.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
    }

    private static string QuoteForLog(string value)
        => value.Contains(' ') ? '"' + value + '"' : value;

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Мусорный архив не мешает работе.
        }
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SteamWorkshopBrowser/1.0");
        return client;
    }
}
