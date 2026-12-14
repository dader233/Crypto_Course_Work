namespace Messenger.Contracts.Contacts;

public sealed record CreateContactRequest(string Login);

public sealed record ContactResponse(Guid UserId, string Login);

public sealed record ContactRequestResponse(
    Guid UserId,
    string Login,
    DateTimeOffset CreatedAtUtc);
