using System.IO;
using System.Net;
using System.Net.Http;
using SteamWorkshopBrowser.Helpers;
using SteamWorkshopBrowser.Models;

namespace SteamWorkshopBrowser.Services;

/// <summary>
/// Последний резерв: прямая ссылка file_url из Steam Web API (старые моды).
/// Поддерживает Range-докачку и проверку размера.
/// </summary>
public sealed class DirectUrlModDownloader : IModDownloader
{
    private static readonly HttpClient Http = CreateHttpClient();
    private readonly LogService _log;

    public DirectUrlModDownloader(LogService log)
    {
        _log = log;
    }

    public DownloadSource Source => DownloadSource.DirectUrl;

    public async Task<DownloadResult> DownloadAsync(
        DownloadContext context,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        var details = context.Details;
        if (string.IsNullOrWhiteSpace(details.FileUrl))
        {
            throw new ModDownloadException(
                DownloadFailureKind.NotFound,
                "У мода нет прямой ссылки на файл. Нужен вход в Steam или SteamCMD.");
        }

        Directory.CreateDirectory(context.StagingDirectory);
        var fileName = BuildFileName(details);
        var destination = FileSystemHelpers.SafeCombine(context.StagingDirectory, fileName);
        var partPath = destination + ".swbpart";

        var total = details.FileSize;
        long existing = 0;

        if (File.Exists(destination) && total > 0 && new FileInfo(destination).Length == total)
        {
            progress?.Report(new DownloadProgress
            {
                BytesReceived = total,
                TotalBytes = total,
                Stage = "verify"
            });
            return new DownloadResult
            {
                Success = true,
                ManifestId = details.ManifestId,
                Bytes = total,
                Source = DownloadSource.DirectUrl,
                DestinationPath = context.StagingDirectory
            };
        }

        if (File.Exists(partPath))
        {
            existing = new FileInfo(partPath).Length;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, details.FileUrl);
        if (existing > 0)
        {
            request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(existing, null);
        }

        using var response = await Http
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && existing > 0)
        {
            TryDelete(partPath);
            existing = 0;
            return await DownloadAsync(context, progress, cancellationToken).ConfigureAwait(false);
        }

        response.EnsureSuccessStatusCode();

        var append = response.StatusCode == HttpStatusCode.PartialContent && existing > 0;
        if (!append)
        {
            existing = 0;
        }

        var contentLength = response.Content.Headers.ContentLength ?? 0;
        total = contentLength > 0 ? contentLength + existing : Math.Max(total, existing);
        if (total <= 0)
        {
            total = details.FileSize;
        }

        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var target = new FileStream(
            partPath,
            append ? FileMode.Append : FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            128 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        var buffer = new byte[128 * 1024];
        var received = existing;
        var lastReport = DateTime.UtcNow;

        progress?.Report(new DownloadProgress
        {
            BytesReceived = received,
            TotalBytes = total,
            Stage = "download"
        });

        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (context.PauseGate is not null)
                {
                    await context.PauseGate.WaitIfPausedAsync(cancellationToken).ConfigureAwait(false);
                }

                var read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                received += read;

                var now = DateTime.UtcNow;
                if (now - lastReport >= TimeSpan.FromMilliseconds(150))
                {
                    lastReport = now;
                    progress?.Report(new DownloadProgress
                    {
                        BytesReceived = received,
                        TotalBytes = total,
                        Stage = "download"
                    });
                }
            }
        }
        catch (Exception ex) when (FileSystemHelpers.IsDiskFull(ex))
        {
            throw new ModDownloadException(DownloadFailureKind.DiskFull, "Недостаточно места на диске.", ex);
        }

        await target.FlushAsync(cancellationToken).ConfigureAwait(false);
        target.Close();

        var finalSize = new FileInfo(partPath).Length;
        if (details.FileSize > 0 && finalSize != details.FileSize)
        {
            TryDelete(partPath);
            throw new ModDownloadException(
                DownloadFailureKind.InvalidContent,
                $"Размер скачанного файла ({finalSize}) не совпал с ожидаемым ({details.FileSize}).");
        }

        progress?.Report(new DownloadProgress
        {
            BytesReceived = finalSize,
            TotalBytes = finalSize,
            Stage = "verify"
        });

        TryDelete(destination);
        File.Move(partPath, destination, true);

        _log.Info($"DirectUrl: мод {details.Id} скачан ({FileSystemHelpers.FormatBytes(finalSize)}).");

        return new DownloadResult
        {
            Success = true,
            ManifestId = details.ManifestId,
            Bytes = finalSize,
            Source = DownloadSource.DirectUrl,
            DestinationPath = context.StagingDirectory
        };
    }

    private static string BuildFileName(ModDetails details)
    {
        var raw = string.IsNullOrWhiteSpace(details.FileName) ? details.Title : details.FileName;
        var name = Path.GetFileName(raw.Replace('\\', '/'));
        name = FileSystemHelpers.SanitizeFolderName(name, 120);
        return string.IsNullOrWhiteSpace(name) ? details.Id + ".bin" : name;
    }

    private static void TryDelete(string path)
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
            // Не критично.
        }
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SteamWorkshopBrowser/1.0");
        return client;
    }
}
