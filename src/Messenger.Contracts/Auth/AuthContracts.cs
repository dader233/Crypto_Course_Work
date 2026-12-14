namespace Messenger.Contracts.Auth;

public sealed record RegisterRequest(string Login, string Password);

public sealed record LoginRequest(string Login, string Password);

public sealed record AuthUserResponse(Guid UserId, string Login);

public sealed record AuthResponse(
    string Token,
    DateTimeOffset ExpiresAtUtc,
    AuthUserResponse User);

public sealed record ApiErrorResponse(string Error);
