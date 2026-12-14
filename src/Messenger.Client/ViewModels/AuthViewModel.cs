using System.Net;
using Messenger.Client.Mvvm;
using Messenger.Client.Services;
using Messenger.Client.Validation;
using Messenger.Contracts.Auth;

namespace Messenger.Client.ViewModels;

public sealed class AuthViewModel : ObservableObject
{
    private readonly IAuthApiClient _api;
    private readonly SessionStore _sessionStore;
    private string _login = string.Empty;
    private string _password = string.Empty;
    private string _passwordConfirmation = string.Empty;
    private string _errorMessage = string.Empty;
    private string _statusMessage = string.Empty;
    private bool _isBusy;
    private bool _isRegistrationView;

    public AuthViewModel(
        IAuthApiClient api,
        SessionStore sessionStore)
    {
        _api = api;
        _sessionStore = sessionStore;
        RegisterCommand = new AsyncRelayCommand(
            RegisterAsync,
            HandleUnexpectedError,
            () => !IsBusy && !IsAuthenticated);
        LoginCommand = new AsyncRelayCommand(
            LoginAsync,
            HandleUnexpectedError,
            () => !IsBusy && !IsAuthenticated);
        LogoutCommand = new AsyncRelayCommand(
            LogoutAsync,
            HandleUnexpectedError,
            () => !IsBusy && IsAuthenticated);
        ShowRegistrationCommand = new RelayCommand(
            ShowRegistration,
            () => !IsBusy && !IsAuthenticated);
        ShowLoginCommand = new RelayCommand(
            ShowLogin,
            () => !IsBusy && !IsAuthenticated);
    }

    public string Login
    {
        get => _login;
        set => SetProperty(ref _login, value);
    }

    public string Password
    {
        get => _password;
        set => SetProperty(ref _password, value);
    }

    public string PasswordConfirmation
    {
        get => _passwordConfirmation;
        set => SetProperty(ref _passwordConfirmation, value);
    }

    public string ErrorMessage
    {
        get => _errorMessage;
        private set => SetProperty(ref _errorMessage, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!SetProperty(ref _isBusy, value))
            {
                return;
            }

            OnPropertyChanged(nameof(IsNotBusy));
            RaiseCommandStates();
        }
    }

    public bool IsNotBusy => !IsBusy;

    public bool IsAuthenticated => _sessionStore.IsAuthenticated;

    public bool IsNotAuthenticated => !IsAuthenticated;

    public bool IsRegistrationView
    {
        get => _isRegistrationView;
        private set
        {
            if (SetProperty(ref _isRegistrationView, value))
            {
                OnPropertyChanged(nameof(IsLoginView));
            }
        }
    }

    public bool IsLoginView => !IsRegistrationView;

    public string CurrentUserLabel =>
        _sessionStore.Current is { } session
            ? $"Вы вошли как {session.User.Login}."
            : string.Empty;

    public AsyncRelayCommand RegisterCommand { get; }

    public AsyncRelayCommand LoginCommand { get; }

    public AsyncRelayCommand LogoutCommand { get; }

    public RelayCommand ShowRegistrationCommand { get; }

    public RelayCommand ShowLoginCommand { get; }

    private async Task RegisterAsync()
    {
        ClearMessages();
        if (!AuthInputValidator.TryValidateRegistration(
                Login,
                Password,
                PasswordConfirmation,
                out string normalizedLogin,
                out string validationError))
        {
            ErrorMessage = validationError;
            return;
        }

        IsBusy = true;
        try
        {
            AuthUserResponse response = await _api.RegisterAsync(
                normalizedLogin,
                Password);
            Login = response.Login;
            Password = string.Empty;
            PasswordConfirmation = string.Empty;
            IsRegistrationView = false;
            StatusMessage =
                $"Аккаунт @{response.Login} создан. Теперь войдите.";
        }
        catch (AuthApiException exception)
        {
            ErrorMessage = exception.Message;
        }
        catch (OperationCanceledException)
        {
            ErrorMessage = "Операция отменена.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task LoginAsync()
    {
        ClearMessages();
        if (!AuthInputValidator.TryValidateLoginForm(
                Login,
                Password,
                out string normalizedLogin,
                out string validationError))
        {
            ErrorMessage = validationError;
            return;
        }

        IsBusy = true;
        try
        {
            AuthResponse response = await _api.LoginAsync(
                normalizedLogin,
                Password);
            _sessionStore.Set(response);
            Password = string.Empty;
            PasswordConfirmation = string.Empty;
            StatusMessage = "Вход выполнен.";
            NotifySessionChanged();
        }
        catch (AuthApiException exception)
        {
            ErrorMessage = exception.Message;
        }
        catch (OperationCanceledException)
        {
            ErrorMessage = "Операция отменена.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task LogoutAsync()
    {
        ClearMessages();
        AuthResponse? session = _sessionStore.Current;
        if (session is null)
        {
            FinishLocalLogout("Сессия уже завершена.");
            return;
        }

        IsBusy = true;
        try
        {
            await _api.LogoutAsync(session.Token);
            FinishLocalLogout("Сессия завершена.");
        }
        catch (AuthApiException exception)
            when (exception.StatusCode == HttpStatusCode.Unauthorized)
        {
            FinishLocalLogout("Сессия уже завершена.");
        }
        catch (AuthApiException)
        {
            FinishLocalLogout(
                "Локальная сессия завершена. Сервер не подтвердил отзыв.");
        }
        catch (OperationCanceledException)
        {
            ErrorMessage = "Операция отменена.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ShowRegistration()
    {
        ClearMessages();
        Password = string.Empty;
        PasswordConfirmation = string.Empty;
        IsRegistrationView = true;
    }

    private void ShowLogin()
    {
        ClearMessages();
        Password = string.Empty;
        PasswordConfirmation = string.Empty;
        IsRegistrationView = false;
    }

    private void FinishLocalLogout(string statusMessage)
    {
        _sessionStore.Clear();
        Password = string.Empty;
        PasswordConfirmation = string.Empty;
        IsRegistrationView = false;
        StatusMessage = statusMessage;
        NotifySessionChanged();
    }

    private void NotifySessionChanged()
    {
        OnPropertyChanged(nameof(IsAuthenticated));
        OnPropertyChanged(nameof(IsNotAuthenticated));
        OnPropertyChanged(nameof(CurrentUserLabel));
        RaiseCommandStates();
    }

    private void ClearMessages()
    {
        ErrorMessage = string.Empty;
        StatusMessage = string.Empty;
    }

    private void HandleUnexpectedError(Exception _)
    {
        ErrorMessage = "Произошла непредвиденная ошибка. Повторите действие.";
        IsBusy = false;
    }

    private void RaiseCommandStates()
    {
        RegisterCommand.RaiseCanExecuteChanged();
        LoginCommand.RaiseCanExecuteChanged();
        LogoutCommand.RaiseCanExecuteChanged();
        ShowRegistrationCommand.RaiseCanExecuteChanged();
        ShowLoginCommand.RaiseCanExecuteChanged();
    }
}
