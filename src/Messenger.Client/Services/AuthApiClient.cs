using System.Net.Http;
using Messenger.Contracts.Auth;

namespace Messenger.Client.Services;

public sealed class AuthApiClient : IAuthApiClient
{
    private readonly ApiTransport _transport;

    public AuthApiClient(HttpClient httpClient, Uri? serverAddress = null)
    {
        _transport = new ApiTransport(httpClient, serverAddress);
    }

    public async Task<AuthUserResponse> RegisterAsync(
        string login,
        string password,
        CancellationToken cancellationToken = default)
    {
        AuthUserResponse response = await _transport.PostAsync<AuthUserResponse>(
            "api/auth/register",
            token: string.Empty,
            new RegisterRequest(login, password),
            cancellationToken).ConfigureAwait(false);
        return ValidateUser(response);
    }

    public async Task<AuthResponse> LoginAsync(
        string login,
        string password,
        CancellationToken cancellationToken = default)
    {
        AuthResponse response = await _transport.PostAsync<AuthResponse>(
            "api/auth/login",
            token: string.Empty,
            new LoginRequest(login, password),
            cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(response.Token))
        {
            throw InvalidResponse();
        }

        return response with { User = ValidateUser(response.User) };
    }

    public async Task<AuthUserResponse> GetCurrentUserAsync(
        string token,
        CancellationToken cancellationToken = default)
    {
        AuthUserResponse response = await _transport.GetAsync<AuthUserResponse>(
            "api/auth/me",
            token,
            cancellationToken).ConfigureAwait(false);
        return ValidateUser(response);
    }

    public Task LogoutAsync(
        string token,
        CancellationToken cancellationToken = default)
    {
        return _transport.PostAsync(
            "api/auth/logout",
            token,
            body: null,
            cancellationToken);
    }

    private static AuthUserResponse ValidateUser(AuthUserResponse? user)
    {
        if (user is null
            || user.UserId == Guid.Empty
            || string.IsNullOrWhiteSpace(user.Login))
        {
            throw InvalidResponse();
        }

        return user;
    }

    private static ApiException InvalidResponse()
    {
        return new ApiException(
            statusCode: null,
            "Сервер вернул некорректный ответ.");
    }
}
