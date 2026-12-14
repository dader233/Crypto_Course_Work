using Messenger.Contracts.Auth;

namespace Messenger.Client.Services;

public interface IAuthApiClient
{
    Task<AuthUserResponse> RegisterAsync(
        string login,
        string password,
        CancellationToken cancellationToken = default);

    Task<AuthResponse> LoginAsync(
        string login,
        string password,
        CancellationToken cancellationToken = default);

    Task<AuthUserResponse> GetCurrentUserAsync(
        string token,
        CancellationToken cancellationToken = default);

    Task LogoutAsync(
        string token,
        CancellationToken cancellationToken = default);
}
