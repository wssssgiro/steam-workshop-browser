namespace SteamWorkshopBrowser.Services;

/// <summary>Точка сборки всех сервисов приложения.</summary>
public sealed class AppServices : IAsyncDisposable
{
    public AppServices()
    {
        Paths = new AppPaths();
        Log = new LogService(Paths);
        Settings = new SettingsService(Paths, Log);
        History = new HistoryService(Paths, Log);
        Credentials = new CredentialStore(Paths, Log);
        Localization = new LocalizationService();
        Images = new ImageCache();
        Api = new SteamApiClient(Log);
        Resolver = new DependencyResolver(Api, Log);
        Cart = new CartService(Resolver, Api, Images, History, Log);
        Session = new SteamKitSession(Log, Credentials);
        Presets = new GamePresetsService();

        var steamKit = new SteamKitModDownloader(Session, Log);
        SteamCmd = new SteamCmdManager(Paths, Log);
        var steamCmd = new SteamCmdModDownloader(SteamCmd, Paths, Settings, Log);
        var direct = new DirectUrlModDownloader(Log);
        var mirror = new MirrorModDownloader(Log);

        Orchestrator = new DownloadOrchestrator(
            Paths,
            Settings,
            History,
            Localization,
            Log,
            Presets,
            new IModDownloader[] { steamKit, steamCmd, direct, mirror });

        Updates = new UpdateService(Api, Settings, Log);
    }

    public AppPaths Paths { get; }
    public LogService Log { get; }
    public SettingsService Settings { get; }
    public HistoryService History { get; }
    public CredentialStore Credentials { get; }
    public LocalizationService Localization { get; }
    public ImageCache Images { get; }
    public SteamApiClient Api { get; }
    public DependencyResolver Resolver { get; }
    public CartService Cart { get; }
    public SteamKitSession Session { get; }
    public SteamCmdManager SteamCmd { get; }
    public GamePresetsService Presets { get; }
    public DownloadOrchestrator Orchestrator { get; }
    public UpdateService Updates { get; }

    public async ValueTask DisposeAsync()
    {
        try
        {
            Orchestrator.CancelAll();
        }
        catch
        {
            // Закрытие не должно падать.
        }

        try
        {
            await Session.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
            // Игнорируем ошибки закрытия Steam.
        }

        Images.Dispose();
        Api.Dispose();
        Log.Dispose();
    }
}
