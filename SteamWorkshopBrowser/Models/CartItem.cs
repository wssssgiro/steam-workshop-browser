using CommunityToolkit.Mvvm.ComponentModel;
using SteamWorkshopBrowser.Helpers;

namespace SteamWorkshopBrowser.Models;

public partial class CartItem : ObservableObject
{
    public required ulong Id { get; init; }
    public required uint AppId { get; init; }
    public string Title { get; init; } = string.Empty;
    public string PreviewUrl { get; init; } = string.Empty;
    public long FileSize { get; init; }
    public string FileUrl { get; init; } = string.Empty;
    public ulong ManifestId { get; init; }
    public string FileName { get; init; } = string.Empty;
    public bool IsCollection { get; init; }
    public bool IsAvailable { get; init; } = true;
    public string ErrorMessage { get; init; } = string.Empty;
    public IReadOnlyList<ulong> RequiredItems { get; init; } = Array.Empty<ulong>();
    public string GameName { get; init; } = string.Empty;

    [ObservableProperty]
    private System.Windows.Media.ImageSource? _previewImage;

    [ObservableProperty]
    private bool _isBlocked;

    [ObservableProperty]
    private string _blockReason = string.Empty;

    [ObservableProperty]
    private bool _isAlreadyInstalled;

    public string SizeText => FileSize > 0 ? FileSystemHelpers.FormatBytes(FileSize) : "—";

    public string WorkshopUrl => $"https://steamcommunity.com/sharedfiles/filedetails/?id={Id}";

    public string IdText => Id.ToString();

    public static CartItem FromDetails(ModDetails details, string gameName = "")
    {
        return new CartItem
        {
            Id = details.Id,
            AppId = details.AppId,
            Title = string.IsNullOrWhiteSpace(details.Title) ? details.Id.ToString() : details.Title,
            PreviewUrl = details.PreviewUrl,
            FileSize = details.FileSize,
            FileUrl = details.FileUrl,
            ManifestId = details.ManifestId,
            FileName = details.FileName,
            IsCollection = details.IsCollection,
            IsAvailable = details.IsAvailable,
            ErrorMessage = details.IsAvailable ? string.Empty : BuildUnavailableText(details),
            RequiredItems = details.RequiredItems.ToArray(),
            GameName = gameName
        };
    }

    private static string BuildUnavailableText(ModDetails details)
    {
        if (details.Banned)
        {
            return string.IsNullOrWhiteSpace(details.BanReason) ? "Banned" : details.BanReason;
        }

        if (details.Visibility != 0)
        {
            return "Private";
        }

        return details.Result switch
        {
            9 => "NotFound",
            15 => "AccessDenied",
            _ => $"Result {details.Result}"
        };
    }
}
