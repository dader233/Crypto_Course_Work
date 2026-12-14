using Messenger.Contracts.Contacts;

namespace Messenger.Server.Contacts;

public enum ContactResultStatus
{
    Success,
    InvalidInput,
    NotFound,
    Conflict
}

public sealed record ContactResult<T>(
    ContactResultStatus Status,
    T? Value,
    string? Error = null);
