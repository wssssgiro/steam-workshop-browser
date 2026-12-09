using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QRCoder;
using SteamKit2.Authentication;
using SteamWorkshopBrowser.Services;

namespace SteamWorkshopBrowser.ViewModels;

public sealed partial class LoginViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly Dispatcher _dispatcher;
    private CancellationTokenSource? _loginCts;
    private TaskCompletionSource<string>? _guardTcs;
    private bool _closing;

    public LoginViewModel(AppServices services)
    {
        _services = services;
        _dispatcher = System.Windows.Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        _services.Session.StateChanged += OnSessionChanged;
        RefreshState();
    }

    [ObservableProperty]
    private string _username = string.Empty;

    [ObservableProperty]
    private string _password = string.Empty;

    [ObservableProperty]
    private string _guardCode = string.Empty;

    [ObservableProperty]
    private string _guardPrompt = string.Empty;

    [ObservableProperty]
    private bool _isGuardPending;

    [ObservableProperty]
    private bool _isQrVisible;

    [ObservableProperty]
    private ImageSource? _qrImage;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    private bool _isLoggedIn;

    [ObservableProperty]
    private string _accountName = string.Empty;

    public event Action? LoginStateChanged;
    public event Action? CloseRequested;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    partial void OnErrorMessageChanged(string value)
    {
        OnPropertyChanged(nameof(HasError));
    }

    [RelayCommand]
    private async Task LoginAsync()
    {
        if (IsBusy)
        {
            return;
        }

        ErrorMessage = string.Empty;
        if (string.IsNullOrWhiteSpace(Username))
        {
            ErrorMessage = _services.Localization.Get("Login_NeedUsername");
            return;
        }

        if (string.IsNullOrEmpty(Password))
        {
            ErrorMessage = _services.Localization.Get("Login_NeedPassword");
            return;
        }

        _loginCts = new CancellationTokenSource();
        IsBusy = true;
        StatusMessage = _services.Localization.Get("Login_Working");

        var authenticator = new InteractiveAuthenticator
        {
            EmailCodeProvider = (email, previousInvalid) => RequestGuardCodeAsync(
                _services.Localization.Format("Login_GuardHintEmail", email), previousInvalid),
            DeviceCodeProvider = previousInvalid => RequestGuardCodeAsync(
                _services.Localization.Get("Login_GuardHintDevice"), previousInvalid),
            DeviceConfirmationProvider = () =>
            {
                SetUi(() => StatusMessage = _services.Localization.Get("Login_DeviceConfirm"));
                return Task.FromResult(true);
            }
        };

        try
        {
            var result = await _services.Session
                .LoginWithCredentialsAsync(Username.Trim(), Password, authenticator, _loginCts.Token)
                .ConfigureAwait(true);

            Password = string.Empty;
            GuardCode = string.Empty;
            IsGuardPending = false;
            IsQrVisible = false;
            QrImage = null;
            StatusMessage = _services.Localization.Format("Login_Success", result.AccountName);
            RefreshState();
            LoginStateChanged?.Invoke();
        }
        catch (OperationCanceledException)
        {
            StatusMessage = _services.Localization.Get("Login_Cancelled");
        }
        catch (AuthenticationException ex)
        {
            ErrorMessage = _services.Localization.Format("Login_Failed", Describe(ex.Result));
        }
        catch (SteamConnectionException ex)
        {
            ErrorMessage = _services.Localization.Format("Login_Failed", ex.Message);
        }
        catch (Exception ex)
        {
            ErrorMessage = _services.Localization.Format("Login_Failed", ex.Message);
        }
        finally
        {
            IsBusy = false;
            IsGuardPending = false;
            _guardTcs = null;
            _loginCts?.Dispose();
            _loginCts = null;
        }
    }

    [RelayCommand]
    private async Task LoginQrAsync()
    {
        if (IsBusy)
        {
            return;
        }

        ErrorMessage = string.Empty;
        _loginCts = new CancellationTokenSource();
        IsBusy = true;
        IsQrVisible = true;
        StatusMessage = _services.Localization.Get("Login_QrWaiting");

        try
        {
            var result = await _services.Session
                .LoginWithQrAsync(
                    url => SetUi(() =>
                    {
                        QrImage = CreateQrImage(url);
                        IsQrVisible = true;
                    }),
                    _loginCts.Token)
                .ConfigureAwait(true);

            IsQrVisible = false;
            QrImage = null;
            StatusMessage = _services.Localization.Format("Login_Success", result.AccountName);
            RefreshState();
            LoginStateChanged?.Invoke();
        }
        catch (OperationCanceledException)
        {
            StatusMessage = _services.Localization.Get("Login_Cancelled");
        }
        catch (Exception ex)
        {
            ErrorMessage = _services.Localization.Format("Login_Failed", ex.Message);
        }
        finally
        {
            IsBusy = false;
            IsQrVisible = false;
            _loginCts?.Dispose();
            _loginCts = null;
        }
    }

    [RelayCommand]
    private void SubmitGuard()
    {
        var tcs = _guardTcs;
        if (tcs is null)
        {
            return;
        }

        _guardTcs = null;
        IsGuardPending = false;
        tcs.TrySetResult(GuardCode.Trim());
    }

    [RelayCommand]
    private void CancelGuard()
    {
        _guardTcs?.TrySetException(new OperationCanceledException());
        _guardTcs = null;
        IsGuardPending = false;
        _loginCts?.Cancel();
    }

    [RelayCommand]
    private async Task LogoutAsync()
    {
        IsBusy = true;
        try
        {
            await _services.Session.LogoutAsync().ConfigureAwait(true);
            StatusMessage = _services.Localization.Get("Login_LoggedOut");
            RefreshState();
            LoginStateChanged?.Invoke();
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        _closing = true;
        _loginCts?.Cancel();
        _guardTcs?.TrySetException(new OperationCanceledException());
        _guardTcs = null;
        CloseRequested?.Invoke();
    }

    public void CloseSilently()
    {
        _closing = true;
        _loginCts?.Cancel();
        _guardTcs?.TrySetException(new OperationCanceledException());
        _guardTcs = null;
    }

    public void PrepareForShow()
    {
        _closing = false;
        RefreshState();
        StatusMessage = IsLoggedIn
            ? _services.Localization.Format("Login_Success", AccountName)
            : _services.Localization.Get("Login_NotLoggedIn");
    }

    private async Task<string> RequestGuardCodeAsync(string prompt, bool previousInvalid)
    {
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _guardTcs = tcs;
        SetUi(() =>
        {
            GuardPrompt = previousInvalid
                ? prompt + " " + _services.Localization.Get("Login_GuardRetry")
                : prompt;
            GuardCode = string.Empty;
            IsGuardPending = true;
            StatusMessage = _services.Localization.Get("Login_GuardWaiting");
        });

        try
        {
            var token = _loginCts?.Token ?? CancellationToken.None;
            return await tcs.Task.WaitAsync(token).ConfigureAwait(false);
        }
        finally
        {
            SetUi(() =>
            {
                IsGuardPending = false;
                StatusMessage = _services.Localization.Get("Login_Working");
            });
        }
    }

    private void OnSessionChanged()
    {
        SetUi(RefreshState);
        SetUi(() => LoginStateChanged?.Invoke());
    }

    private void RefreshState()
    {
        IsLoggedIn = _services.Session.IsLoggedIn;
        AccountName = _services.Session.AccountName ?? string.Empty;
        if (IsLoggedIn)
        {
            Username = AccountName;
        }
    }

    private void SetUi(Action action)
    {
        if (_closing)
        {
            return;
        }

        if (_dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            _dispatcher.BeginInvoke(action);
        }
    }

    private static string Describe(SteamKit2.EResult result) => result switch
    {
        SteamKit2.EResult.InvalidPassword => "неверный пароль",
        SteamKit2.EResult.AccountLogonDenied or SteamKit2.EResult.AccountLoginDeniedNeedTwoFactor =>
            "требуется код Steam Guard",
        SteamKit2.EResult.TwoFactorCodeMismatch => "неверный код Steam Guard",
        SteamKit2.EResult.InvalidLoginAuthCode => "неверный код из письма",
        SteamKit2.EResult.RateLimitExceeded or SteamKit2.EResult.AccountLoginDeniedThrottle =>
            "слишком много попыток, попробуйте позже",
        SteamKit2.EResult.AccountDisabled or SteamKit2.EResult.AccountLockedDown => "аккаунт заблокирован",
        SteamKit2.EResult.ServiceUnavailable or SteamKit2.EResult.TryAnotherCM =>
            "сервис Steam временно недоступен",
        _ => result.ToString()
    };

    private static ImageSource? CreateQrImage(string url)
    {
        try
        {
            using var generator = new QRCodeGenerator();
            using var data = generator.CreateQrCode(url, QRCodeGenerator.ECCLevel.Q);
            var png = new PngByteQRCode(data).GetGraphic(8);
            using var stream = new MemoryStream(png);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }
}
