using SteamKit2;
using SteamKit2.Authentication;
using SteamKit2.Internal;
using SteamWorkshopBrowser.Models;

namespace SteamWorkshopBrowser.Services;

/// <summary>
/// Управляет подключениями SteamKit: анонимным (для публичных модов) и
/// пользовательским (для модов, требующих владения игрой). Пароль никогда не хранится,
/// сохраняется только refresh-токен через <see cref="CredentialStore"/>.
/// </summary>
public sealed class SteamKitSession : IAsyncDisposable
{
    private readonly LogService _log;
    private readonly CredentialStore _credentials;
    private readonly SemaphoreSlim _loginGate = new(1, 1);
    private readonly SemaphoreSlim _connectionGate = new(1, 1);
    private SteamConnection? _anonymous;
    private SteamConnection? _user;
    private SteamLoginResult? _currentUser;

    public SteamKitSession(LogService log, CredentialStore credentials)
    {
        _log = log;
        _credentials = credentials;
    }

    public SteamLoginResult? CurrentUser => _currentUser;

    public bool IsLoggedIn => _currentUser is not null && _user is { IsConnected: true, IsLoggedOn: true };

    public string? AccountName => _currentUser?.AccountName;

    public event Action? StateChanged;

    /// <summary>
    /// Пробует восстановить сохранённый вход по refresh-токену. Не бросает исключений.
    /// </summary>
    public async Task<bool> TryRestoreAsync(CancellationToken cancellationToken = default)
    {
        var saved = _credentials.Load();
        if (saved is null || string.IsNullOrWhiteSpace(saved.RefreshToken))
        {
            return false;
        }

        await _loginGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_currentUser is not null)
            {
                return true;
            }

            await DisposeUserLockedAsync().ConfigureAwait(false);

            SteamConnection? connection = null;
            try
            {
                connection = await SteamConnection.ConnectAsync(_log, cancellationToken).ConfigureAwait(false);
                await connection.LogOnWithRefreshTokenAsync(saved.AccountName, saved.RefreshToken, cancellationToken)
                    .ConfigureAwait(false);

                _user = connection;
                _currentUser = new SteamLoginResult
                {
                    SteamId = connection.SteamId?.ConvertToUInt64() ?? saved.SteamId,
                    AccountName = saved.AccountName,
                    RefreshToken = saved.RefreshToken
                };

                _log.Info($"Steam: восстановлен вход аккаунта {saved.AccountName}.");
                RaiseStateChanged();
                return true;
            }
            catch (OperationCanceledException)
            {
                if (connection is not null)
                {
                    await connection.DisposeAsync().ConfigureAwait(false);
                }

                throw;
            }
            catch (SteamConnectionException ex)
            {
                if (connection is not null)
                {
                    await connection.DisposeAsync().ConfigureAwait(false);
                }

                if (IsDeadToken(ex.Result))
                {
                    _credentials.Clear();
                    _log.Warn("Сохранённый Steam-токен больше не действует; потребуется повторный вход.");
                }
                else
                {
                    _log.Warn("Не удалось восстановить вход в Steam: " + ex.Message);
                }

                return false;
            }
            catch (Exception ex)
            {
                if (connection is not null)
                {
                    await connection.DisposeAsync().ConfigureAwait(false);
                }

                _log.Warn("Не удалось восстановить вход в Steam: " + ex.Message);
                return false;
            }
        }
        finally
        {
            _loginGate.Release();
        }
    }

    /// <summary>
    /// Вход по логину и паролю. Код Steam Guard запрашивается через <paramref name="authenticator"/>.
    /// </summary>
    public async Task<SteamLoginResult> LoginWithCredentialsAsync(
        string username,
        string password,
        IAuthenticator authenticator,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(username))
        {
            throw new ArgumentException("Не указано имя аккаунта Steam.", nameof(username));
        }

        if (string.IsNullOrEmpty(password))
        {
            throw new ArgumentException("Не указан пароль Steam.", nameof(password));
        }

        await _loginGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        SteamConnection? connection = null;
        try
        {
            await DisposeUserLockedAsync().ConfigureAwait(false);
            connection = await SteamConnection.ConnectAsync(_log, cancellationToken).ConfigureAwait(false);

            var details = new AuthSessionDetails
            {
                Username = username.Trim(),
                Password = password,
                DeviceFriendlyName = "SteamWorkshopBrowser",
                PlatformType = EAuthTokenPlatformType.k_EAuthTokenPlatformType_SteamClient,
                ClientOSType = EOSType.Windows10,
                IsPersistentSession = true,
                WebsiteID = "Client",
                Authenticator = authenticator
            };

            var session = await connection.Client.Authentication
                .BeginAuthSessionViaCredentialsAsync(details)
                .WaitAsync(TimeSpan.FromSeconds(90), cancellationToken)
                .ConfigureAwait(false);

            var poll = await session.PollingWaitForResultAsync(cancellationToken).ConfigureAwait(false);
            return await FinishLoginLockedAsync(connection, poll, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            if (connection is not null && !ReferenceEquals(connection, _user))
            {
                await connection.DisposeAsync().ConfigureAwait(false);
            }

            throw;
        }
        finally
        {
            _loginGate.Release();
        }
    }

    /// <summary>
    /// Вход по QR-коду. <paramref name="onQrUrl"/> вызывается при появлении/обновлении ссылки.
    /// </summary>
    public async Task<SteamLoginResult> LoginWithQrAsync(
        Action<string> onQrUrl,
        CancellationToken cancellationToken = default)
    {
        await _loginGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        SteamConnection? connection = null;
        try
        {
            await DisposeUserLockedAsync().ConfigureAwait(false);
            connection = await SteamConnection.ConnectAsync(_log, cancellationToken).ConfigureAwait(false);

            var details = new AuthSessionDetails
            {
                DeviceFriendlyName = "SteamWorkshopBrowser",
                PlatformType = EAuthTokenPlatformType.k_EAuthTokenPlatformType_SteamClient,
                ClientOSType = EOSType.Windows10,
                IsPersistentSession = true,
                WebsiteID = "Client"
            };

            var session = await connection.Client.Authentication
                .BeginAuthSessionViaQRAsync(details)
                .WaitAsync(TimeSpan.FromSeconds(90), cancellationToken)
                .ConfigureAwait(false);

            session.ChallengeURLChanged = () => onQrUrl(session.ChallengeURL);
            onQrUrl(session.ChallengeURL);

            var poll = await session.PollingWaitForResultAsync(cancellationToken).ConfigureAwait(false);
            return await FinishLoginLockedAsync(connection, poll, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            if (connection is not null && !ReferenceEquals(connection, _user))
            {
                await connection.DisposeAsync().ConfigureAwait(false);
            }

            throw;
        }
        finally
        {
            _loginGate.Release();
        }
    }

    private async Task<SteamLoginResult> FinishLoginLockedAsync(
        SteamConnection connection,
        AuthPollResult poll,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(poll.RefreshToken))
        {
            throw new SteamConnectionException("Steam не выдал refresh-токен", EResult.Fail);
        }

        var account = string.IsNullOrWhiteSpace(poll.AccountName) ? "steam_user" : poll.AccountName;
        await connection.LogOnWithRefreshTokenAsync(account, poll.RefreshToken, cancellationToken).ConfigureAwait(false);

        var result = new SteamLoginResult
        {
            SteamId = connection.SteamId?.ConvertToUInt64() ?? 0,
            AccountName = account,
            RefreshToken = poll.RefreshToken
        };

        _user = connection;
        _currentUser = result;
        _credentials.Save(new SteamCredentials
        {
            SteamId = result.SteamId,
            AccountName = result.AccountName,
            RefreshToken = result.RefreshToken
        });

        _log.Info($"Steam: выполнен вход аккаунта {account}.");
        RaiseStateChanged();
        return result;
    }

    public async Task LogoutAsync(CancellationToken cancellationToken = default)
    {
        await _loginGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await DisposeUserLockedAsync().ConfigureAwait(false);
            _credentials.Clear();
            _currentUser = null;
            _log.Info("Steam: выполнен выход из аккаунта.");
            RaiseStateChanged();
        }
        finally
        {
            _loginGate.Release();
        }
    }

    /// <summary>
    /// Возвращает пользовательское подключение, если вход выполнен, иначе анонимное.
    /// Может вернуть null, если анонимный вход невозможен.
    /// </summary>
    public async Task<SteamConnection?> GetConnectionForDownloadAsync(CancellationToken cancellationToken = default)
    {
        if (_currentUser is not null)
        {
            var user = await EnsureUserConnectionAsync(cancellationToken).ConfigureAwait(false);
            if (user is not null)
            {
                return user;
            }
        }

        return await GetAnonymousConnectionAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<SteamConnection> GetAnonymousConnectionAsync(CancellationToken cancellationToken = default)
    {
        await _connectionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_anonymous is { IsConnected: true, IsLoggedOn: true })
            {
                return _anonymous;
            }

            if (_anonymous is not null)
            {
                await _anonymous.DisposeAsync().ConfigureAwait(false);
                _anonymous = null;
            }

            var connection = await SteamConnection.ConnectAsync(_log, cancellationToken).ConfigureAwait(false);
            try
            {
                await connection.LogOnAnonymousAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                await connection.DisposeAsync().ConfigureAwait(false);
                throw;
            }

            _anonymous = connection;
            _log.Info("Steam: анонимное подключение готово.");
            return connection;
        }
        finally
        {
            _connectionGate.Release();
        }
    }

    private async Task<SteamConnection?> EnsureUserConnectionAsync(CancellationToken cancellationToken)
    {
        await _connectionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_user is { IsConnected: true, IsLoggedOn: true })
            {
                return _user;
            }

            var saved = _credentials.Load();
            if (saved is null)
            {
                return null;
            }

            if (_user is not null)
            {
                await _user.DisposeAsync().ConfigureAwait(false);
                _user = null;
            }

            var connection = await SteamConnection.ConnectAsync(_log, cancellationToken).ConfigureAwait(false);
            try
            {
                await connection.LogOnWithRefreshTokenAsync(saved.AccountName, saved.RefreshToken, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await connection.DisposeAsync().ConfigureAwait(false);
                _log.Warn("Не удалось переподключиться к Steam: " + ex.Message);
                return null;
            }

            _user = connection;
            _currentUser ??= new SteamLoginResult
            {
                SteamId = connection.SteamId?.ConvertToUInt64() ?? saved.SteamId,
                AccountName = saved.AccountName,
                RefreshToken = saved.RefreshToken
            };

            return connection;
        }
        finally
        {
            _connectionGate.Release();
        }
    }

    private async Task DisposeUserLockedAsync()
    {
        if (_user is not null)
        {
            await _user.DisposeAsync().ConfigureAwait(false);
            _user = null;
        }
    }

    private static bool IsDeadToken(EResult result)
        => result is EResult.InvalidPassword or EResult.AccessDenied or EResult.Expired
            or EResult.Revoked or EResult.LogonSessionReplaced or EResult.InvalidSignature;

    private void RaiseStateChanged()
    {
        try
        {
            StateChanged?.Invoke();
        }
        catch (Exception ex)
        {
            _log.Warn("Ошибка обработчика состояния Steam: " + ex.Message);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await DisposeUserLockedAsync().ConfigureAwait(false);
        _currentUser = null;

        if (_anonymous is not null)
        {
            await _anonymous.DisposeAsync().ConfigureAwait(false);
            _anonymous = null;
        }

        _loginGate.Dispose();
        _connectionGate.Dispose();
    }
}

/// <summary>
/// Интерактивный аутентификатор Steam Guard для WPF. UI задаёт обработчики,
/// которые показывают поля ввода кода.
/// </summary>
public sealed class InteractiveAuthenticator : IAuthenticator
{
    /// <summary>(email/domain, previous code invalid) =&gt; код письма.</summary>
    public Func<string, bool, Task<string>>? EmailCodeProvider { get; set; }

    /// <summary>(previous code invalid) =&gt; код мобильного приложения.</summary>
    public Func<bool, Task<string>>? DeviceCodeProvider { get; set; }

    /// <summary>Подтверждение входа в мобильном приложении Steam.</summary>
    public Func<Task<bool>>? DeviceConfirmationProvider { get; set; }

    public Task<string> GetEmailCodeAsync(string email, bool previousCodeInvalid)
        => EmailCodeProvider?.Invoke(email, previousCodeInvalid)
           ?? Task.FromException<string>(new InvalidOperationException("Требуется код Steam Guard из письма."));

    public Task<string> GetDeviceCodeAsync(bool previousCodeInvalid)
        => DeviceCodeProvider?.Invoke(previousCodeInvalid)
           ?? Task.FromException<string>(new InvalidOperationException("Требуется код мобильного аутентификатора Steam."));

    public Task<bool> AcceptDeviceConfirmationAsync()
        => DeviceConfirmationProvider?.Invoke()
           ?? Task.FromResult(false);
}
