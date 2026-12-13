namespace Messenger.Server.Auth;

public sealed record RegisterRequest(string Login, string Password);

public sealed record LoginRequest(string Login, string Password);

public sealed record AuthUserResponse(Guid UserId, string Login);

public sealed record AuthResponse(
    string Token,
    DateTimeOffset ExpiresAtUtc,
    AuthUserResponse User);

public enum AuthResultStatus
{
    Success,
    InvalidInput,
    DuplicateLogin,
    InvalidCredentials
}

public sealed record AuthResult<T>(
    AuthResultStatus Status,
    T? Value,
    string? Error = null);
