using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using SteamWorkshopBrowser.Helpers;
using SteamWorkshopBrowser.Models;

namespace SteamWorkshopBrowser.Services;

/// <summary>
/// Загрузчик через публичные зеркала Steam Workshop для игр,
/// где Valve блокирует анонимное скачивание по протоколам SteamKit/SteamCMD.
/// Зеркала перебираются по очереди (авторотация); ошибки классифицируются честно.
/// </summary>
public sealed class MirrorModDownloader : IModDownloader
{
    private static readonly HttpClient Http = CreateHttpClient();

    /// <summary>Порядок зеркал: живой хост запоминается и пробуется первым в следующий раз.</summary>
    private static readonly object MirrorLock = new();
    private static readonly List<string> MirrorHosts = new()
    {
        "backend-02.steamworkshopdownloader.io",
        "backend-03.steamworkshopdownloader.io",
        "backend-01.steamworkshopdownloader.io",
        "steamworkshopdownloader.io",
    };
    private static int _preferredMirrorIndex;

    private readonly LogService _log;

    public MirrorModDownloader(LogService log)
    {
        _log = log;
    }

    public DownloadSource Source => DownloadSource.Mirror;

    private static string MirrorUrl(string path) => $"https://{MirrorHosts[_preferredMirrorIndex]}/{path.TrimStart('/')}";

    private static void RotateMirror()
    {
        lock (MirrorLock)
        {
            _preferredMirrorIndex = (_preferredMirrorIndex + 1) % MirrorHosts.Count;
        }
    }

    private static void PromoteMirror(int index)
    {
        lock (MirrorLock)
        {
            if (index >= 0 && index < MirrorHosts.Count)
            {
                _preferredMirrorIndex = index;
            }
        }
    }

    /// <summary>Классифицирует исключение сети/HTTP честно, вместо обобщённого «зеркала перегружены».</summary>
    private static ModDownloadException Classify(Exception ex, string host)
    {
        if (ex is HttpRequestException hre)
        {
            var inner = hre.InnerException;
            if (inner is SocketException se)
            {
                if (se.SocketErrorCode == SocketError.HostNotFound)
                {
                    return new ModDownloadException(DownloadFailureKind.MirrorUnavailable,
                        $"Зеркало {host} недоступно: хост не существует (DNS не резолвится).");
                }
                return new ModDownloadException(DownloadFailureKind.MirrorUnavailable,
                    $"Зеркало {host} недоступно: ошибка сети ({se.SocketErrorCode}).");
            }
            if (hre.StatusCode is >= HttpStatusCode.InternalServerError or HttpStatusCode.RequestTimeout)
            {
                return new ModDownloadException(DownloadFailureKind.MirrorOverloaded,
                    $"Зеркало {host} перегружено (HTTP {(int)hre.StatusCode}).");
            }
            if (hre.StatusCode == HttpStatusCode.TooManyRequests)
            {
                return new ModDownloadException(DownloadFailureKind.MirrorRateLimited,
                    $"Зеркало {host} ограничило частоту запросов (429). Попробуйте позже.");
            }
            if (hre.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
            {
                return new ModDownloadException(DownloadFailureKind.MirrorUnavailable,
                    $"Зеркало {host} отклонило запрос ({(int)hre.StatusCode}).");
            }
            return new ModDownloadException(DownloadFailureKind.MirrorUnavailable,
                $"Зеркало {host} недоступно: {hre.Message}.");
        }

        return new ModDownloadException(DownloadFailureKind.MirrorUnavailable,
            $"Зеркало {host} недоступно: {ex.Message}.");
    }

    public async Task<DownloadResult> DownloadAsync(
        DownloadContext context,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        var details = context.Details;
        var publishedFileId = details.Id;
        ModDownloadException? lastFailure = null;

        // Перебираем зеркала по кругу: максимум MirrorHosts.Count попыток.
        for (var attempt = 0; attempt < MirrorHosts.Count; attempt++)
        {
            var host = MirrorHosts[_preferredMirrorIndex];
            var currentIndex = _preferredMirrorIndex;

            _log.Info($"MirrorModDownloader: Попытка запроса мода {publishedFileId} через зеркало {host} (попытка {attempt + 1}/{MirrorHosts.Count})...");

            try
            {
                var downloadUrl = await RequestWorkshopDownloadAsync(host, publishedFileId, cancellationToken).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(downloadUrl))
                {
                    throw new ModDownloadException(DownloadFailureKind.MirrorOverloaded,
                        $"Зеркало {host} не смогло подготовить файл (таймаут сборки архива).");
                }

                PromoteMirror(currentIndex); // живое зеркало — первым в следующий раз
                return await DownloadFromUrlAsync(downloadUrl, context, progress, cancellationToken).ConfigureAwait(false);
            }
            catch (ModDownloadException ex)
            {
                lastFailure = ex;
                _log.Warn($"Зеркало {host} для {publishedFileId}: {ex.Message}");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastFailure = Classify(ex, host);
                _log.Warn($"Зеркало {host} для {publishedFileId}: {lastFailure.Message}");
            }

            RotateMirror();
        }

        throw lastFailure ?? new ModDownloadException(DownloadFailureKind.MirrorUnavailable,
            "Все зеркала мастерской недоступны.");
    }

    private async Task<DownloadResult> DownloadFromUrlAsync(
        string downloadUrl,
        DownloadContext context,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        var details = context.Details;
        var publishedFileId = details.Id;

        Directory.CreateDirectory(context.StagingDirectory);
        var tempZip = Path.Combine(context.StagingDirectory, $"{publishedFileId}_mirror.zip");

        try
        {
            using var response = await Http.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var totalBytes = response.Content.Headers.ContentLength ?? details.FileSize;
            long receivedBytes = 0;

            await using (var remoteStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var fileStream = File.Create(tempZip))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await remoteStream.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    receivedBytes += read;

                    progress?.Report(new DownloadProgress
                    {
                        BytesReceived = receivedBytes,
                        TotalBytes = totalBytes > 0 ? totalBytes : receivedBytes,
                        Stage = "downloading"
                    });
                }
            }

            // 3. Распаковка архива в staging directory
            progress?.Report(new DownloadProgress
            {
                BytesReceived = receivedBytes,
                TotalBytes = receivedBytes,
                Stage = "extracting"
            });

            if (File.Exists(tempZip))
            {
                try
                {
                    ZipFile.ExtractToDirectory(tempZip, context.StagingDirectory, overwriteFiles: true);
                }
                catch
                {
                    // Если не ZIP (например, бинарник .bin или .gma), оставляем как есть
                }
                finally
                {
                    try { File.Delete(tempZip); } catch { /* ignore */ }
                }
            }

            return new DownloadResult
            {
                Success = true,
                ManifestId = details.ManifestId,
                Bytes = receivedBytes,
                Source = DownloadSource.Mirror,
                DestinationPath = context.StagingDirectory
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (HttpRequestException hre)
        {
            _log.Error($"Ошибка при загрузке с зеркала ({downloadUrl})", hre);
            throw Classify(hre, MirrorHosts[_preferredMirrorIndex]);
        }
        catch (Exception ex)
        {
            _log.Error($"Ошибка при загрузке с зеркала ({downloadUrl})", ex);
            throw new ModDownloadException(
                DownloadFailureKind.MirrorUnavailable,
                "Не удалось завершить загрузку через зеркало: " + ex.Message,
                ex);
        }
        finally
        {
            if (File.Exists(tempZip))
            {
                try { File.Delete(tempZip); } catch { /* ignore */ }
            }
        }
    }

    private static async Task<string?> RequestWorkshopDownloadAsync(string host, ulong publishedFileId, CancellationToken cancellationToken)
    {
        var requestPayload = new
        {
            publishedFileId = publishedFileId,
            collection = false,
            extract = true,
            direct = false
        };

        var jsonContent = new StringContent(
            JsonSerializer.Serialize(requestPayload),
            Encoding.UTF8,
            "application/json");

        try
        {
            using var requestResponse = await Http.PostAsync(
                $"https://{host}/api/download/request",
                jsonContent,
                cancellationToken).ConfigureAwait(false);

            if (!requestResponse.IsSuccessStatusCode)
            {
                throw new HttpRequestException($"HTTP {(int)requestResponse.StatusCode}", null, requestResponse.StatusCode);
            }

            var json = await requestResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("uuid", out var uuidProp))
            {
                var uuid = uuidProp.GetString();
                if (!string.IsNullOrWhiteSpace(uuid))
                {
                    // Ожидаем завершения сборки архива сервером (до 15 секунд)
                    for (var i = 0; i < 15; i++)
                    {
                        await Task.Delay(1000, cancellationToken).ConfigureAwait(false);

                        var statusPayload = new { uuids = new[] { uuid } };
                        var statusContent = new StringContent(
                            JsonSerializer.Serialize(statusPayload),
                            Encoding.UTF8,
                            "application/json");

                        using var statusResponse = await Http.PostAsync(
                            $"https://{host}/api/download/status",
                            statusContent,
                            cancellationToken).ConfigureAwait(false);

                        if (!statusResponse.IsSuccessStatusCode)
                        {
                            continue;
                        }

                        var statusJson = await statusResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                        using var statusDoc = JsonDocument.Parse(statusJson);
                        if (statusDoc.RootElement.TryGetProperty(uuid, out var itemStatus))
                        {
                            var status = itemStatus.TryGetProperty("status", out var s) ? s.GetString() : null;
                            if (status == "prepared")
                            {
                                return $"https://{host}/api/download/transmit?uuid={uuid}";
                            }

                            if (status == "error")
                            {
                                break;
                            }
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (HttpRequestException)
        {
            throw; // классифицируем в вызывающем коде
        }
        catch (Exception ex)
        {
            throw new HttpRequestException($"Ошибка протокола зеркала: {ex.Message}", ex);
        }

        return null;
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
        return client;
    }
}
