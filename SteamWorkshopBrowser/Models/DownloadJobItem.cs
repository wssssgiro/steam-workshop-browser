using CommunityToolkit.Mvvm.ComponentModel;
using SteamWorkshopBrowser.Helpers;

namespace SteamWorkshopBrowser.Models;

/// <summary>Элемент очереди загрузок, отображаемый в интерфейсе.</summary>
public partial class DownloadJobItem : ObservableObject
{
    public required ModDetails Details { get; init; }
    public required string GameName { get; init; }

    public ulong Id => Details.Id;
    public uint AppId => Details.AppId;
    public string Title => string.IsNullOrWhiteSpace(Details.Title) ? Details.Id.ToString() : Details.Title;
    public string PreviewUrl => Details.PreviewUrl;
    public string WorkshopUrl => Details.WorkshopUrl;

    public PauseGate PauseGate { get; } = new();
    public CancellationTokenSource Cancellation { get; private set; } = new();
    public DownloadContext? Context { get; set; }
    public int Attempt { get; set; }
    public DateTime LastUiUpdate { get; set; }
    public string StageKey { get; set; } = string.Empty;

    /// <summary>Задача загрузки выполняется прямо сейчас (включая финализацию).</summary>
    public bool IsRunning { get; set; }

    [ObservableProperty]
    private DownloadStatus _status = DownloadStatus.Queued;

    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    private long _bytesReceived;

    [ObservableProperty]
    private long _totalBytes;

    [ObservableProperty]
    private double _speed;

    [ObservableProperty]
    private string _message = string.Empty;

    [ObservableProperty]
    private string _stageText = string.Empty;

    [ObservableProperty]
    private DownloadSource? _source;

    [ObservableProperty]
    private ulong _manifestId;

    [ObservableProperty]
    private string _destinationPath = string.Empty;

    [ObservableProperty]
    private bool _isLoginRequired;

    [ObservableProperty]
    private bool _isGameNotOwned;

    [ObservableProperty]
    private bool _isPaused;

    public string SourceText => Source switch
    {
        DownloadSource.SteamKit => "SteamKit2",
        DownloadSource.SteamCmd => "SteamCMD",
        DownloadSource.DirectUrl => "Direct URL",
        DownloadSource.Mirror => App.Services?.Localization.Get("Source_Mirror") ?? "Mirror",
        _ => string.Empty
    };

    /// <summary>Одна строка без «висящих» разделителей, когда часть полей пуста.</summary>
    public string DetailsLine
    {
        get
        {
            var parts = new List<string>(3);
            if (!string.IsNullOrWhiteSpace(StatusText))
            {
                parts.Add(StatusText);
            }

            if (!string.IsNullOrWhiteSpace(StageText))
            {
                parts.Add(StageText);
            }

            if (!string.IsNullOrWhiteSpace(SourceText))
            {
                parts.Add(SourceText);
            }

            return string.Join(" · ", parts);
        }
    }

    public string ProgressText => TotalBytes > 0
        ? $"{Progress:0.0}% · {FileSystemHelpers.FormatBytes(BytesReceived)} / {FileSystemHelpers.FormatBytes(TotalBytes)}"
        : BytesReceived > 0
            ? FileSystemHelpers.FormatBytes(BytesReceived)
            : string.Empty;

    public string SpeedText => Speed > 1 ? FileSystemHelpers.FormatBytes((long)Speed) + "/с" : string.Empty;

    /// <summary>Оценка оставшегося времени на основе текущей скорости.</summary>
    public string EtaText
    {
        get
        {
            if (TotalBytes <= 0 || Speed <= 1 || Status != DownloadStatus.Downloading)
            {
                return string.Empty;
            }

            var remaining = TotalBytes - BytesReceived;
            if (remaining <= 0)
            {
                return string.Empty;
            }

            var seconds = remaining / Speed;
            string text;
            if (seconds < 60)
            {
                text = $"{seconds:0} с";
            }
            else if (seconds < 3600)
            {
                text = $"{(int)(seconds / 60)} мин {seconds % 60:0} с";
            }
            else
            {
                text = $"{(int)(seconds / 3600)} ч {(int)(seconds % 3600 / 60)} мин";
            }

            return $"~{text}";
        }
    }

    public bool CanPause => Status == DownloadStatus.Downloading;

    public bool CanResume => Status == DownloadStatus.Paused;

    public bool CanCancel => Status is DownloadStatus.Queued or DownloadStatus.Downloading
        or DownloadStatus.Paused or DownloadStatus.WaitingForLogin;

    public bool CanRetry => Status is DownloadStatus.Failed or DownloadStatus.Cancelled
        or DownloadStatus.GameNotOwned or DownloadStatus.DiskFull
        or DownloadStatus.NotFound or DownloadStatus.Banned;

    public bool CanOpenFolder => !string.IsNullOrWhiteSpace(DestinationPath) && Directory.Exists(DestinationPath);

    public bool IsFinished => Status is DownloadStatus.Completed or DownloadStatus.Cancelled
        or DownloadStatus.Failed or DownloadStatus.Banned or DownloadStatus.NotFound
        or DownloadStatus.GameNotOwned or DownloadStatus.DiskFull;

    /// <summary>
    /// Флаг блокировки загрузки защитой Valve (AccessDenied / NoSubscription / LoginRequired).
    /// Используется интерфейсом для вывода кнопки мгновенного перехода к зеркалу.
    /// </summary>
    public bool IsBlockedByValve => IsLoginRequired || IsGameNotOwned ||
        Status is DownloadStatus.WaitingForLogin or DownloadStatus.GameNotOwned;

    public void ResetForRetry()
    {
        Cancellation.Dispose();
        Cancellation = new CancellationTokenSource();
        Attempt = 0;
        Speed = 0;
        IsLoginRequired = false;
        IsGameNotOwned = false;
        Message = string.Empty;
        IsPaused = false;
        PauseGate.Resume();
    }

    public void Cancel()
    {
        try
        {
            Cancellation.Cancel();
        }
        catch
        {
            // Уже отменено.
        }
    }

    partial void OnBytesReceivedChanged(long value)
    {
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(EtaText));
    }

    partial void OnTotalBytesChanged(long value)
    {
        OnPropertyChanged(nameof(ProgressText));
    }

    partial void OnProgressChanged(double value)
    {
        OnPropertyChanged(nameof(ProgressText));
    }

    partial void OnSpeedChanged(double value)
    {
        OnPropertyChanged(nameof(SpeedText));
        OnPropertyChanged(nameof(EtaText));
    }

    partial void OnStatusChanged(DownloadStatus value)
    {
        OnPropertyChanged(nameof(CanPause));
        OnPropertyChanged(nameof(CanResume));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(IsFinished));
        OnPropertyChanged(nameof(IsBlockedByValve));
    }

    partial void OnIsLoginRequiredChanged(bool value)
    {
        OnPropertyChanged(nameof(IsBlockedByValve));
    }

    partial void OnIsGameNotOwnedChanged(bool value)
    {
        OnPropertyChanged(nameof(IsBlockedByValve));
    }

    partial void OnStatusTextChanged(string value)
    {
        OnPropertyChanged(nameof(DetailsLine));
    }

    partial void OnStageTextChanged(string value)
    {
        OnPropertyChanged(nameof(DetailsLine));
    }

    partial void OnSourceChanged(DownloadSource? value)
    {
        OnPropertyChanged(nameof(SourceText));
        OnPropertyChanged(nameof(DetailsLine));
    }

    partial void OnDestinationPathChanged(string value)
    {
        OnPropertyChanged(nameof(CanOpenFolder));
    }
}
