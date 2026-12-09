using SteamWorkshopBrowser.Models;

namespace SteamWorkshopBrowser.Services;

/// <summary>
/// Канал загрузки одного мода. Все реализации пишут содержимое в
/// <see cref="DownloadContext.StagingDirectory"/> и не перемещают его в папку игры —
/// это делает <see cref="DownloadOrchestrator"/>.
/// </summary>
public interface IModDownloader
{
    DownloadSource Source { get; }

    Task<DownloadResult> DownloadAsync(
        DownloadContext context,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken);
}
