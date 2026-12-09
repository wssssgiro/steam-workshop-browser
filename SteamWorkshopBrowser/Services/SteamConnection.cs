using System.Collections.Concurrent;
using SteamKit2;
using SteamKit2.Authentication;
using SteamKit2.CDN;
using SteamWorkshopBrowser.Models;

namespace SteamWorkshopBrowser.Services;

public sealed class SteamConnectionException : Exception
{
    public SteamConnectionException(string message, EResult result) : base($"{message} ({result})")
    {
        Result = result;
    }

    public EResult Result { get; }
}

/// <summary>
/// Одно подключение к Steam: анонимное или авторизованное. Держит CallbackManager и CDN-клиент.
/// </summary>
public sealed class SteamConnection : IAsyncDisposable
{
    private readonly SteamClient _client;
    private readonly CallbackManager _callbacks;
    private readonly CancellationTokenSource _pumpCts = new();
    private readonly SemaphoreSlim _serverLock = new(1, 1);
    private readonly SemaphoreSlim _appInfoLock = new(1, 1);
    private readonly ConcurrentDictionary<uint, uint> _workshopDepots = new();
    private readonly SteamKit2.CDN.Client _cdn;
    private readonly LogService _log;
    private Task? _pumpTask;
    private TaskCompletionSource<SteamClient.ConnectedCallback>? _connected;
    private TaskCompletionSource<SteamUser.LoggedOnCallback>? _loggedOn;
    private IReadOnlyList<Server>? _servers;
    private DateTime _serversAt;

    private SteamConnection(SteamClient client, LogService log)
    {
        _client = client;
        _log = log;
        _callbacks = new CallbackManager(client);
        _cdn = new SteamKit2.CDN.Client(client);

        _callbacks.Subscribe<SteamClient.ConnectedCallback>(OnConnected);
        _callbacks.Subscribe<SteamClient.DisconnectedCallback>(OnDisconnected);
        _callbacks.Subscribe<SteamUser.LoggedOnCallback>(OnLoggedOn);
        _callbacks.Subscribe<SteamUser.LoggedOffCallback>(OnLoggedOff);
    }

    public SteamClient Client => _client;
    public SteamUser User => _client.GetRequiredHandler<SteamUser>();
    public SteamApps Apps => _client.GetRequiredHandler<SteamApps>();
    public SteamContent Content => _client.GetRequiredHandler<SteamContent>();
    public SteamKit2.CDN.Client Cdn => _cdn;

    public bool IsConnected { get; private set; }
    public bool IsLoggedOn { get; private set; }
    public bool IsAnonymous { get; private set; }
    public SteamID? SteamId { get; private set; }

    public static async Task<SteamConnection> ConnectAsync(LogService log, CancellationToken cancellationToken)
    {
        var connection = new SteamConnection(new SteamClient(), log);
        connection._connected = new TaskCompletionSource<SteamClient.ConnectedCallback>(TaskCreationOptions.RunContinuationsAsynchronously);
        connection._pumpTask = Task.Run(() => connection.PumpCallbacksAsync(connection._pumpCts.Token));
        connection._client.Connect();

        try
        {
            await connection._connected.Task.WaitAsync(TimeSpan.FromSeconds(35), cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw new SteamConnectionException("Не удалось подключиться к сети Steam", EResult.Timeout);
        }

        return connection;
    }

    public async Task LogOnAnonymousAsync(CancellationToken cancellationToken)
    {
        if (!IsConnected)
        {
            throw new SteamConnectionException("Нет подключения к Steam", EResult.NoConnection);
        }

        _loggedOn = new TaskCompletionSource<SteamUser.LoggedOnCallback>(TaskCreationOptions.RunContinuationsAsynchronously);
        User.LogOnAnonymous(new SteamUser.AnonymousLogOnDetails
        {
            ClientLanguage = "english"
        });

        var callback = await WaitLoggedOnAsync(cancellationToken).ConfigureAwait(false);
        if (callback.Result != EResult.OK)
        {
            throw new SteamConnectionException("Анонимный вход в Steam отклонён", callback.Result);
        }

        IsAnonymous = true;
        IsLoggedOn = true;
    }

    public async Task LogOnWithRefreshTokenAsync(
        string accountName,
        string refreshToken,
        CancellationToken cancellationToken)
    {
        if (!IsConnected)
        {
            throw new SteamConnectionException("Нет подключения к Steam", EResult.NoConnection);
        }

        _loggedOn = new TaskCompletionSource<SteamUser.LoggedOnCallback>(TaskCreationOptions.RunContinuationsAsynchronously);
        User.LogOn(new SteamUser.LogOnDetails
        {
            Username = accountName,
            AccessToken = refreshToken,
            ShouldRememberPassword = true,
            ClientLanguage = "english",
            LoginID = (uint)Random.Shared.Next(1, int.MaxValue)
        });

        var callback = await WaitLoggedOnAsync(cancellationToken).ConfigureAwait(false);
        if (callback.Result != EResult.OK)
        {
            throw new SteamConnectionException("Steam отклонил вход по сохранённому токену", callback.Result);
        }

        IsAnonymous = false;
        IsLoggedOn = true;
    }

    private async Task<SteamUser.LoggedOnCallback> WaitLoggedOnAsync(CancellationToken cancellationToken)
    {
        var source = _loggedOn ?? throw new InvalidOperationException("LogOn не был начат.");
        try
        {
            return await source.Task.WaitAsync(TimeSpan.FromSeconds(60), cancellationToken).ConfigureAwait(false);
        }
        catch (SteamConnectionException)
        {
            throw;
        }
        catch (TimeoutException)
        {
            throw new SteamConnectionException("Steam не ответил на вход", EResult.Timeout);
        }
    }

    public async Task<uint> GetWorkshopDepotAsync(uint appId, CancellationToken cancellationToken)
    {
        if (_workshopDepots.TryGetValue(appId, out var cached))
        {
            return cached;
        }

        await _appInfoLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_workshopDepots.TryGetValue(appId, out cached))
            {
                return cached;
            }

            uint depot = appId;
            try
            {
                var resultSet = await Apps.PICSGetProductInfo(new SteamApps.PICSRequest(appId), null, false)
                    .ToTask()
                    .WaitAsync(TimeSpan.FromSeconds(30), cancellationToken)
                    .ConfigureAwait(false);

                if (resultSet?.Results is not { } results)
                {
                    return depot;
                }

                foreach (var result in results)
                {
                    if (!result.Apps.TryGetValue(appId, out var info))
                    {
                        continue;
                    }

                    var depots = info.KeyValues["depots"];
                    var workshopDepot = depots["workshopdepot"].AsUnsignedInteger();
                    if (workshopDepot > 0)
                    {
                        depot = workshopDepot;
                    }

                    break;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.Warn($"Не удалось прочитать appinfo {appId}, используется AppID как depot: {ex.Message}");
            }

            _workshopDepots[appId] = depot;
            return depot;
        }
        finally
        {
            _appInfoLock.Release();
        }
    }

    public async Task<SteamApps.DepotKeyCallback> GetDepotKeyAsync(
        uint depotId,
        uint appId,
        CancellationToken cancellationToken)
    {
        return await Apps.GetDepotDecryptionKey(depotId, appId)
            .ToTask()
            .WaitAsync(TimeSpan.FromSeconds(30), cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<ulong> GetManifestRequestCodeAsync(
        uint depotId,
        uint appId,
        ulong manifestId,
        CancellationToken cancellationToken)
    {
        return await Content.GetManifestRequestCode(depotId, appId, manifestId, "public", null)
            .WaitAsync(TimeSpan.FromSeconds(30), cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<SteamContent.CDNAuthToken?> GetCdnAuthTokenAsync(
        uint appId,
        uint depotId,
        string host,
        CancellationToken cancellationToken)
    {
        try
        {
            return await Content.GetCDNAuthToken(appId, depotId, host)
                .WaitAsync(TimeSpan.FromSeconds(20), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.Warn($"Не удалось получить CDN-токен для {host}: {ex.Message}");
            return null;
        }
    }

    public async Task<IReadOnlyList<Server>> GetServersAsync(uint appId, CancellationToken cancellationToken)
    {
        await _serverLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_servers is not null && DateTime.UtcNow - _serversAt < TimeSpan.FromMinutes(15))
            {
                return _servers;
            }

            var servers = await Content.GetServersForSteamPipe(null, 25)
                .WaitAsync(TimeSpan.FromSeconds(30), cancellationToken)
                .ConfigureAwait(false);

            _servers = servers
                .Where(x => x.AllowedAppIds.Length == 0 || x.AllowedAppIds.Contains(appId))
                .Where(x => string.Equals(x.Type, "CDN", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(x.Type, "SteamCache", StringComparison.OrdinalIgnoreCase))
                .OrderBy(x => x.WeightedLoad)
                .ToList();

            if (_servers.Count == 0)
            {
                _servers = servers.OrderBy(x => x.WeightedLoad).ToList();
            }

            _serversAt = DateTime.UtcNow;
            return _servers;
        }
        finally
        {
            _serverLock.Release();
        }
    }

    public async Task<EResult> GetAppOwnershipResultAsync(uint appId, CancellationToken cancellationToken)
    {
        try
        {
            var callback = await Apps.GetAppOwnershipTicket(appId)
                .ToTask()
                .WaitAsync(TimeSpan.FromSeconds(20), cancellationToken)
                .ConfigureAwait(false);
            return callback.Result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.Warn($"Проверка владения игрой {appId} не удалась: {ex.Message}");
            return EResult.Fail;
        }
    }

    private void OnConnected(SteamClient.ConnectedCallback callback)
    {
        IsConnected = true;
        _log.Debug("Steam: соединение установлено.");
        _connected?.TrySetResult(callback);
    }

    private void OnDisconnected(SteamClient.DisconnectedCallback callback)
    {
        IsConnected = false;
        IsLoggedOn = false;
        _log.Warn("Steam: соединение разорвано" + (callback.UserInitiated ? " (по запросу)." : "."));
        _connected?.TrySetException(new SteamConnectionException("Соединение со Steam разорвано", EResult.NoConnection));
        _loggedOn?.TrySetException(new SteamConnectionException("Соединение со Steam разорвано", EResult.NoConnection));
    }

    private void OnLoggedOn(SteamUser.LoggedOnCallback callback)
    {
        if (callback.Result == EResult.OK)
        {
            SteamId = callback.ClientSteamID;
            IsLoggedOn = true;
        }

        _loggedOn?.TrySetResult(callback);
    }

    private void OnLoggedOff(SteamUser.LoggedOffCallback callback)
    {
        IsLoggedOn = false;
    }

    private async Task PumpCallbacksAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await _callbacks.RunWaitCallbackAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Нормальное завершение.
        }
        catch (Exception ex)
        {
            _log.Error("Ошибка обработчика Steam-событий", ex);
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (IsLoggedOn)
            {
                User.LogOff();
            }

            if (IsConnected)
            {
                _client.Disconnect();
            }
        }
        catch
        {
            // Игнорируем ошибки при закрытии.
        }

        _pumpCts.Cancel();
        if (_pumpTask is not null)
        {
            try
            {
                await _pumpTask.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            }
            catch
            {
                // Не блокируем закрытие приложения.
            }
        }

        _cdn.Dispose();
        _pumpCts.Dispose();
        _serverLock.Dispose();
        _appInfoLock.Dispose();
    }
}
