namespace Messenger.Server.Contacts;

public sealed record CreateContactRequest(string Login);

public sealed record ContactResponse(Guid UserId, string Login);

public sealed record ContactRequestResponse(
    Guid UserId,
    string Login,
    DateTimeOffset CreatedAtUtc);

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
