using SteamWorkshopBrowser.Helpers;

namespace SteamWorkshopBrowser.Models;

public enum DownloadStatus
{
    Queued,
    Downloading,
    Verifying,
    Paused,
    WaitingForLogin,
    Completed,
    Failed,
    Cancelled,
    GameNotOwned,
    Banned,
    NotFound,
    DiskFull
}

public enum DownloadSource
{
    SteamKit,
    SteamCmd,
    DirectUrl,
    Mirror
}

public enum DownloadFailureKind
{
    Unknown,
    Transient,
    LoginRequired,
    GameNotOwned,
    Banned,
    NotFound,
    DiskFull,
    Cancelled,
    InvalidContent,
    MirrorUnavailable,
    MirrorRateLimited,
    MirrorOverloaded
}

public sealed record DownloadProgress
{
    public long BytesReceived { get; init; }
    public long TotalBytes { get; init; }
    public string Stage { get; init; } = string.Empty;
    public double ItemProgress => TotalBytes > 0 ? Math.Clamp(BytesReceived * 100.0 / TotalBytes, 0, 100) : 0;
}

public sealed class DownloadResult
{
    public bool Success { get; init; }
    public string? Message { get; init; }
    public ulong ManifestId { get; init; }
    public long Bytes { get; init; }
    public DownloadSource Source { get; init; }
    public string? DestinationPath { get; init; }
}

public sealed class ModDownloadException : Exception
{
    public ModDownloadException(DownloadFailureKind kind, string message, Exception? inner = null)
        : base(message, inner)
    {
        Kind = kind;
    }

    public DownloadFailureKind Kind { get; }
}

public sealed class DownloadContext
{
    public required ModDetails Details { get; init; }
    public required uint AppId { get; init; }
    public required GameProfile Profile { get; init; }
    public required AppSettings Settings { get; init; }
    public required string WorkDirectory { get; init; }
    public required string FinalDirectory { get; init; }
    public required string StagingDirectory { get; init; }
    public required bool IsUpdate { get; init; }
    public PauseGate? PauseGate { get; init; }
}

public sealed record DownloadBatchProgress
{
    public required ulong ItemId { get; init; }
    public DownloadStatus Status { get; init; }
    public double ItemProgress { get; init; }
    public long BytesReceived { get; init; }
    public long TotalBytes { get; init; }
    public string? Message { get; init; }
    public bool LoginRequired { get; init; }
    public bool GameNotOwned { get; init; }
    public DownloadSource? Source { get; init; }
    public ulong ManifestId { get; init; }
    public string? DestinationPath { get; init; }
}

public sealed record CartAddOutcome
{
    public int AddedCount { get; init; }
    public int SkippedCount { get; init; }
    public int FailedCount { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
    public IReadOnlyList<CartItem> AddedItems { get; init; } = Array.Empty<CartItem>();

    public bool Success => AddedCount > 0 || SkippedCount > 0;
}
