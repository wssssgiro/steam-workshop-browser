namespace SteamWorkshopBrowser.Models;

public sealed class ModDetails
{
    public ulong Id { get; set; }
    public uint AppId { get; set; }
    public uint CreatorAppId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string PreviewUrl { get; set; } = string.Empty;
    public string FileUrl { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public long FileSize { get; set; }
    public ulong ManifestId { get; set; }
    public int Result { get; set; } = 1;
    public int FileType { get; set; }
    public bool Banned { get; set; }
    public string BanReason { get; set; } = string.Empty;
    public int Visibility { get; set; }
    public long TimeCreated { get; set; }
    public long TimeUpdated { get; set; }
    public bool IsCollection { get; set; }
    public List<ulong> CollectionChildren { get; set; } = new();
    public List<ulong> RequiredItems { get; set; } = new();

    public bool IsAvailable => Result == 1 && !Banned && Visibility == 0;

    public string WorkshopUrl => $"https://steamcommunity.com/sharedfiles/filedetails/?id={Id}";

    public ModDetails CloneWithoutDependencies() => new()
    {
        Id = Id,
        AppId = AppId,
        CreatorAppId = CreatorAppId,
        Title = Title,
        Description = Description,
        PreviewUrl = PreviewUrl,
        FileUrl = FileUrl,
        FileName = FileName,
        FileSize = FileSize,
        ManifestId = ManifestId,
        Result = Result,
        FileType = FileType,
        Banned = Banned,
        BanReason = BanReason,
        Visibility = Visibility,
        TimeCreated = TimeCreated,
        TimeUpdated = TimeUpdated,
        IsCollection = IsCollection,
        CollectionChildren = new List<ulong>(CollectionChildren),
        RequiredItems = new List<ulong>(RequiredItems)
    };
}

public sealed class GameSearchResult
{
    public uint AppId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string TinyImageUrl { get; set; } = string.Empty;
}
