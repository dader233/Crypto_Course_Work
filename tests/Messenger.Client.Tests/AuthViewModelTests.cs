using System.Net;
using Messenger.Client.Services;
using Messenger.Client.ViewModels;
using Messenger.Contracts.Auth;

namespace Messenger.Client.Tests;

public sealed class AuthViewModelTests
{
    [Fact]
    public void ShowRegistration_SwitchesViewsAndClearsPasswords()
    {
        var viewModel = CreateViewModel(new FakeAuthApiClient(), new SessionStore());
        viewModel.Password = "StrongPassword1";
        viewModel.PasswordConfirmation = "StrongPassword1";

        viewModel.ShowRegistrationCommand.Execute(null);

        Assert.True(viewModel.IsRegistrationView);
        Assert.False(viewModel.IsLoginView);
        Assert.Equal(string.Empty, viewModel.Password);
        Assert.Equal(string.Empty, viewModel.PasswordConfirmation);
    }

    [Fact]
    public async Task RegisterCommand_RejectsMismatchedPasswordWithoutApiCall()
    {
        var api = new FakeAuthApiClient();
        var viewModel = CreateViewModel(api, new SessionStore());
        viewModel.Login = "alice";
        viewModel.Password = "StrongPassword1";
        viewModel.PasswordConfirmation = "AnotherPassword1";

        await viewModel.RegisterCommand.ExecuteAsync();

        Assert.Equal(0, api.RegisterCalls);
        Assert.Equal("Пароли не совпадают.", viewModel.ErrorMessage);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task RegisterCommand_SuccessReturnsToLoginAndPrefillsUsername()
    {
        var api = new FakeAuthApiClient();
        var sessionStore = new SessionStore();
        var viewModel = CreateViewModel(api, sessionStore);
        viewModel.ShowRegistrationCommand.Execute(null);
        viewModel.Login = " Alice ";
        viewModel.Password = "StrongPassword1";
        viewModel.PasswordConfirmation = "StrongPassword1";

        await viewModel.RegisterCommand.ExecuteAsync();

        Assert.Equal(1, api.RegisterCalls);
        Assert.Equal("alice", api.LastRegisterLogin);
        Assert.Equal("alice", viewModel.Login);
        Assert.False(viewModel.IsRegistrationView);
        Assert.Equal(string.Empty, viewModel.Password);
        Assert.Equal(string.Empty, viewModel.PasswordConfirmation);
        Assert.Equal(
            "Аккаунт @alice создан. Теперь войдите.",
            viewModel.StatusMessage);
        Assert.False(viewModel.IsAuthenticated);
        Assert.Null(sessionStore.Current);
    }

    [Fact]
    public async Task LoginCommand_RejectsInvalidPasswordBeforeApiCall()
    {
        var api = new FakeAuthApiClient();
        var viewModel = CreateViewModel(api, new SessionStore());
        viewModel.Login = "alice";
        viewModel.Password = "short";

        await viewModel.LoginCommand.ExecuteAsync();

        Assert.Equal(0, api.LoginCalls);
        Assert.Contains("Пароль должен содержать", viewModel.ErrorMessage);
    }

    [Fact]
    public async Task LoginCommand_SuccessStoresSessionWithoutShowingToken()
    {
        const string token = "top-secret-session-token";
        var api = new FakeAuthApiClient
        {
            LoginHandler = (login, _) =>
                Task.FromResult(new AuthResponse(
                    token,
                    DateTimeOffset.UtcNow.AddHours(8),
                    new AuthUserResponse(Guid.NewGuid(), login)))
        };
        var sessionStore = new SessionStore();
        var viewModel = CreateViewModel(api, sessionStore);
        viewModel.Login = "ALICE";
        viewModel.Password = "StrongPassword1";

        await viewModel.LoginCommand.ExecuteAsync();

        Assert.Equal("alice", api.LastLogin);
        Assert.True(viewModel.IsAuthenticated);
        Assert.False(viewModel.IsNotAuthenticated);
        Assert.Contains("alice", viewModel.CurrentUserLabel);
        Assert.Equal("Вход выполнен.", viewModel.StatusMessage);
        Assert.DoesNotContain(token, viewModel.StatusMessage);
        Assert.DoesNotContain(token, viewModel.ErrorMessage);
        Assert.Equal(string.Empty, viewModel.Password);
        Assert.Equal(token, sessionStore.Current?.Token);
    }

    [Fact]
    public async Task LoginCommand_InvalidCredentialsShowsSafeError()
    {
        var api = new FakeAuthApiClient
        {
            LoginHandler = (_, _) => throw new AuthApiException(
                HttpStatusCode.Unauthorized,
                "Неверный логин или пароль.")
        };
        var sessionStore = new SessionStore();
        var viewModel = CreateViewModel(api, sessionStore);
        viewModel.Login = "alice";
        viewModel.Password = "WrongPassword1";

        await viewModel.LoginCommand.ExecuteAsync();

        Assert.Equal("Неверный логин или пароль.", viewModel.ErrorMessage);
        Assert.False(viewModel.IsAuthenticated);
        Assert.Null(sessionStore.Current);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task LogoutCommand_SuccessClearsSessionAndReturnsToLogin()
    {
        var api = new FakeAuthApiClient();
        var sessionStore = new SessionStore();
        var viewModel = CreateViewModel(api, sessionStore);
        viewModel.Login = "alice";
        viewModel.Password = "StrongPassword1";
        await viewModel.LoginCommand.ExecuteAsync();

        await viewModel.LogoutCommand.ExecuteAsync();

        Assert.Equal(1, api.LogoutCalls);
        Assert.False(viewModel.IsAuthenticated);
        Assert.True(viewModel.IsLoginView);
        Assert.Null(sessionStore.Current);
        Assert.Equal("Сессия завершена.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task LogoutCommand_NetworkFailureClearsLocalSessionWithHonestStatus()
    {
        var api = new FakeAuthApiClient();
        var sessionStore = new SessionStore();
        var viewModel = CreateViewModel(api, sessionStore);
        viewModel.Login = "alice";
        viewModel.Password = "StrongPassword1";
        await viewModel.LoginCommand.ExecuteAsync();
        api.LogoutHandler = _ => throw new AuthApiException(
            statusCode: null,
            "Не удалось подключиться к серверу.");

        await viewModel.LogoutCommand.ExecuteAsync();

        Assert.False(viewModel.IsAuthenticated);
        Assert.Null(sessionStore.Current);
        Assert.Equal(
            "Локальная сессия завершена. Сервер не подтвердил отзыв.",
            viewModel.StatusMessage);
        Assert.Equal(string.Empty, viewModel.ErrorMessage);
    }

    [Fact]
    public async Task LogoutCommand_UnauthorizedClearsStaleLocalSession()
    {
        var api = new FakeAuthApiClient();
        var sessionStore = new SessionStore();
        var viewModel = CreateViewModel(api, sessionStore);
        viewModel.Login = "alice";
        viewModel.Password = "StrongPassword1";
        await viewModel.LoginCommand.ExecuteAsync();
        api.LogoutHandler = _ => throw new AuthApiException(
            HttpStatusCode.Unauthorized,
            "Сессия недействительна.");

        await viewModel.LogoutCommand.ExecuteAsync();

        Assert.False(viewModel.IsAuthenticated);
        Assert.Null(sessionStore.Current);
        Assert.Equal("Сессия уже завершена.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task UnexpectedFailure_IsContainedByCommand()
    {
        var api = new FakeAuthApiClient
        {
            LoginHandler = (_, _) =>
                throw new InvalidOperationException("unexpected")
        };
        var viewModel = CreateViewModel(api, new SessionStore());
        viewModel.Login = "alice";
        viewModel.Password = "StrongPassword1";

        await viewModel.LoginCommand.ExecuteAsync();

        Assert.Equal(
            "Произошла непредвиденная ошибка. Повторите действие.",
            viewModel.ErrorMessage);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task BusyLogin_DisablesOtherCommandsUntilCompletion()
    {
        var completion = new TaskCompletionSource<AuthResponse>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var api = new FakeAuthApiClient
        {
            LoginHandler = (_, _) => completion.Task
        };
        var viewModel = CreateViewModel(api, new SessionStore());
        viewModel.Login = "alice";
        viewModel.Password = "StrongPassword1";

        Task login = viewModel.LoginCommand.ExecuteAsync();

        Assert.True(viewModel.IsBusy);
        Assert.False(viewModel.LoginCommand.CanExecute(null));
        Assert.False(viewModel.RegisterCommand.CanExecute(null));
        Assert.False(viewModel.ShowRegistrationCommand.CanExecute(null));
        completion.SetResult(new AuthResponse(
            "token",
            DateTimeOffset.UtcNow.AddHours(8),
            new AuthUserResponse(Guid.NewGuid(), "alice")));
        await login;
        Assert.False(viewModel.IsBusy);
        Assert.True(viewModel.IsAuthenticated);
    }

    private static AuthViewModel CreateViewModel(
        FakeAuthApiClient api,
        SessionStore sessionStore)
    {
        return new AuthViewModel(api, sessionStore);
    }

    private sealed class FakeAuthApiClient : IAuthApiClient
    {
        public int RegisterCalls { get; private set; }

        public int LoginCalls { get; private set; }

        public int LogoutCalls { get; private set; }

        public string? LastRegisterLogin { get; private set; }

        public string? LastLogin { get; private set; }

        public Func<string, string, Task<AuthUserResponse>>? RegisterHandler { get; init; }

        public Func<string, string, Task<AuthResponse>>? LoginHandler { get; set; }

        public Func<string, Task>? LogoutHandler { get; set; }

        public Task<AuthUserResponse> RegisterAsync(
            string login,
            string password,
            CancellationToken cancellationToken = default)
        {
            RegisterCalls++;
            LastRegisterLogin = login;
            return RegisterHandler is not null
                ? RegisterHandler(login, password)
                : Task.FromResult(new AuthUserResponse(Guid.NewGuid(), login));
        }

        public Task<AuthResponse> LoginAsync(
            string login,
            string password,
            CancellationToken cancellationToken = default)
        {
            LoginCalls++;
            LastLogin = login;
            return LoginHandler is not null
                ? LoginHandler(login, password)
                : Task.FromResult(new AuthResponse(
                    "session-token",
                    DateTimeOffset.UtcNow.AddHours(8),
                    new AuthUserResponse(Guid.NewGuid(), login)));
        }

        public Task<AuthUserResponse> GetCurrentUserAsync(
            string token,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new AuthUserResponse(Guid.NewGuid(), "alice"));
        }

        public Task LogoutAsync(
            string token,
            CancellationToken cancellationToken = default)
        {
            LogoutCalls++;
            return LogoutHandler is not null
                ? LogoutHandler(token)
                : Task.CompletedTask;
        }
    }
}
