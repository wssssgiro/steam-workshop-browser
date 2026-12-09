namespace SteamWorkshopBrowser.Models;

public sealed class HistoryEntry
{
    public ulong PublishedFileId { get; set; }
    public uint AppId { get; set; }
    public string GameName { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public ulong ManifestId { get; set; }
    public long FileSize { get; set; }
    public DateTime DownloadedAtUtc { get; set; }
    public string DestinationPath { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public string PreviewUrl { get; set; } = string.Empty;

    [System.Text.Json.Serialization.JsonIgnore]
    public string SizeText => Helpers.FileSystemHelpers.FormatBytes(FileSize);

    [System.Text.Json.Serialization.JsonIgnore]
    public string DateText => DownloadedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
}

public sealed class SteamCredentials
{
    public ulong SteamId { get; set; }
    public string AccountName { get; set; } = string.Empty;
    public string RefreshToken { get; set; } = string.Empty;
}

public sealed class SteamLoginResult
{
    public required ulong SteamId { get; init; }
    public required string AccountName { get; init; }
    public required string RefreshToken { get; init; }
}

public enum LogLevel
{
    Debug,
    Info,
    Warning,
    Error
}

public sealed class LogEntry
{
    public DateTime Timestamp { get; init; } = DateTime.Now;
    public LogLevel Level { get; init; }
    public string Message { get; init; } = string.Empty;
    public string Line => $"{Timestamp:HH:mm:ss} [{Level.ToString().ToUpperInvariant()}] {Message}";
}
