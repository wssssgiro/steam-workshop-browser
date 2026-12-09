namespace SteamWorkshopBrowser.Services;

public sealed class AppPaths
{
    public AppPaths()
    {
        Root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SteamWorkshopBrowser");

        LogsDirectory = Path.Combine(Root, "logs");
        CacheDirectory = Path.Combine(Root, "cache");
        WebViewDataDirectory = Path.Combine(Root, "WebView2");
        SteamCmdDirectory = Path.Combine(Root, "SteamCMD");
        SteamCmdTempDirectory = Path.Combine(Root, "SteamCMD-Temp");
        StagingDirectory = Path.Combine(Root, "staging");
        SettingsFile = Path.Combine(Root, "settings.json");
        HistoryFile = Path.Combine(Root, "history.json");
        CredentialsFile = Path.Combine(Root, "credentials.dat");
        DefaultModsRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "SteamWorkshopMods");

        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(CacheDirectory);
        Directory.CreateDirectory(WebViewDataDirectory);
        Directory.CreateDirectory(SteamCmdTempDirectory);
        Directory.CreateDirectory(StagingDirectory);
        Directory.CreateDirectory(DefaultModsRoot);
    }

    public string Root { get; }
    public string LogsDirectory { get; }
    public string CacheDirectory { get; }
    public string WebViewDataDirectory { get; }
    public string SteamCmdDirectory { get; }
    public string SteamCmdTempDirectory { get; }
    public string StagingDirectory { get; }
    public string SettingsFile { get; }
    public string HistoryFile { get; }
    public string CredentialsFile { get; }
    public string DefaultModsRoot { get; }
    public string TodayLogFile => Path.Combine(LogsDirectory, $"app-{DateTime.Now:yyyyMMdd}.log");
}
