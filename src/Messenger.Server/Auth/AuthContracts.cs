using Messenger.Contracts.Auth;

namespace Messenger.Server.Auth;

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
