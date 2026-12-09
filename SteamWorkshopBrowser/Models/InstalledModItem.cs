using CommunityToolkit.Mvvm.ComponentModel;
using SteamWorkshopBrowser.Helpers;

namespace SteamWorkshopBrowser.Models;

public sealed partial class InstalledModItem : ObservableObject
{
    [ObservableProperty]
    private ulong _id;

    [ObservableProperty]
    private string _title = string.Empty;

    [ObservableProperty]
    private string _folderName = string.Empty;

    [ObservableProperty]
    private string _fullPath = string.Empty;

    [ObservableProperty]
    private long _size;

    [ObservableProperty]
    private string _sizeText = string.Empty;

    [ObservableProperty]
    private DateTime _dateModified;

    [ObservableProperty]
    private string _dateText = string.Empty;

    [ObservableProperty]
    private string _author = string.Empty;

    [ObservableProperty]
    private string _version = string.Empty;

    public bool HasWorkshopId => Id > 0;

    public string WorkshopUrl => HasWorkshopId
        ? $"https://steamcommunity.com/sharedfiles/filedetails/?id={Id}"
        : string.Empty;
}
