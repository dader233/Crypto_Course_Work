using Messenger.Contracts.Contacts;
using Messenger.Server.Auth;
using Messenger.Server.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Messenger.Server.Contacts;

public sealed class ContactService(MessengerDbContext database)
{
    public async Task<ContactResult<ContactResponse>> SendRequestAsync(
        Guid currentUserId,
        CreateContactRequest request,
        CancellationToken cancellationToken)
    {
        if (!LoginRules.TryNormalize(request.Login, out string login))
        {
            return InvalidInput<ContactResponse>("Некорректный логин пользователя.");
        }

        UserAccount? target = await database.Users
            .AsNoTracking()
            .SingleOrDefaultAsync(user => user.Login == login, cancellationToken);
        if (target is null)
        {
            return NotFound<ContactResponse>("Пользователь не найден.");
        }

        if (target.Id == currentUserId)
        {
            return InvalidInput<ContactResponse>("Нельзя добавить себя в контакты.");
        }

        (Guid lowId, Guid highId) =
            ContactRelationship.CanonicalPair(currentUserId, target.Id);
        bool exists = await database.Contacts.AnyAsync(
            contact => contact.UserLowId == lowId && contact.UserHighId == highId,
            cancellationToken);
        if (exists)
        {
            return Conflict<ContactResponse>(
                "Связь уже существует или запрос уже ожидает решения.");
        }

        ContactRelationship relationship = ContactRelationship.Create(
            currentUserId,
            target.Id,
            DateTimeOffset.UtcNow);
        database.Contacts.Add(relationship);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            database.Entry(relationship).State = EntityState.Detached;
            return Conflict<ContactResponse>(
                "Связь уже существует или запрос уже ожидает решения.");
        }

        return Success(new ContactResponse(target.Id, target.Login));
    }

    public async Task<IReadOnlyList<ContactRequestResponse>> GetIncomingRequestsAsync(
        Guid currentUserId,
        CancellationToken cancellationToken)
    {
        return await (
                from contact in database.Contacts.AsNoTracking()
                join user in database.Users.AsNoTracking()
                    on contact.RequesterId equals user.Id
                where contact.AddresseeId == currentUserId
                    && contact.Status == ContactRequestStatus.Pending
                orderby contact.CreatedAtUtc
                select new ContactRequestResponse(
                    user.Id,
                    user.Login,
                    contact.CreatedAtUtc))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ContactRequestResponse>> GetOutgoingRequestsAsync(
        Guid currentUserId,
        CancellationToken cancellationToken)
    {
        return await (
                from contact in database.Contacts.AsNoTracking()
                join user in database.Users.AsNoTracking()
                    on contact.AddresseeId equals user.Id
                where contact.RequesterId == currentUserId
                    && contact.Status == ContactRequestStatus.Pending
                orderby contact.CreatedAtUtc
                select new ContactRequestResponse(
                    user.Id,
                    user.Login,
                    contact.CreatedAtUtc))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ContactResponse>> GetContactsAsync(
        Guid currentUserId,
        CancellationToken cancellationToken)
    {
        Guid[] otherUserIds = await database.Contacts
            .AsNoTracking()
            .Where(contact =>
                contact.Status == ContactRequestStatus.Accepted
                && (contact.UserLowId == currentUserId
                    || contact.UserHighId == currentUserId))
            .Select(contact => contact.UserLowId == currentUserId
                ? contact.UserHighId
                : contact.UserLowId)
            .ToArrayAsync(cancellationToken);

        if (otherUserIds.Length == 0)
        {
            return [];
        }

        return await database.Users
            .AsNoTracking()
            .Where(user => otherUserIds.Contains(user.Id))
            .OrderBy(user => user.Login)
            .Select(user => new ContactResponse(user.Id, user.Login))
            .ToListAsync(cancellationToken);
    }

    public async Task<ContactResult<bool>> AcceptRequestAsync(
        Guid currentUserId,
        Guid requesterId,
        CancellationToken cancellationToken)
    {
        (Guid lowId, Guid highId) =
            ContactRelationship.CanonicalPair(currentUserId, requesterId);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        int updated = await database.Contacts
            .Where(contact =>
                contact.UserLowId == lowId
                && contact.UserHighId == highId
                && contact.RequesterId == requesterId
                && contact.AddresseeId == currentUserId
                && contact.Status == ContactRequestStatus.Pending)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(contact => contact.Status, ContactRequestStatus.Accepted)
                    .SetProperty(contact => contact.AcceptedAtUtc, now),
                cancellationToken);

        return updated == 1
            ? Success(true)
            : NotFound<bool>("Входящий запрос не найден.");
    }

    public async Task<ContactResult<bool>> RejectRequestAsync(
        Guid currentUserId,
        Guid requesterId,
        CancellationToken cancellationToken)
    {
        (Guid lowId, Guid highId) =
            ContactRelationship.CanonicalPair(currentUserId, requesterId);
        int deleted = await database.Contacts
            .Where(contact =>
                contact.UserLowId == lowId
                && contact.UserHighId == highId
                && contact.RequesterId == requesterId
                && contact.AddresseeId == currentUserId
                && contact.Status == ContactRequestStatus.Pending)
            .ExecuteDeleteAsync(cancellationToken);

        return deleted == 1
            ? Success(true)
            : NotFound<bool>("Входящий запрос не найден.");
    }

    public async Task<ContactResult<bool>> DeleteContactAsync(
        Guid currentUserId,
        Guid contactUserId,
        CancellationToken cancellationToken)
    {
        (Guid lowId, Guid highId) =
            ContactRelationship.CanonicalPair(currentUserId, contactUserId);
        int deleted = await database.Contacts
            .Where(contact =>
                contact.UserLowId == lowId
                && contact.UserHighId == highId
                && contact.Status == ContactRequestStatus.Accepted)
            .ExecuteDeleteAsync(cancellationToken);

        return deleted == 1
            ? Success(true)
            : NotFound<bool>("Контакт не найден.");
    }

    private static bool IsUniqueViolation(DbUpdateException exception)
    {
        return exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation
        };
    }

    private static ContactResult<T> Success<T>(T value)
    {
        return new ContactResult<T>(ContactResultStatus.Success, value);
    }

    private static ContactResult<T> InvalidInput<T>(string error)
    {
        return new ContactResult<T>(ContactResultStatus.InvalidInput, default, error);
    }

    private static ContactResult<T> NotFound<T>(string error)
    {
        return new ContactResult<T>(ContactResultStatus.NotFound, default, error);
    }

    private static ContactResult<T> Conflict<T>(string error)
    {
        return new ContactResult<T>(ContactResultStatus.Conflict, default, error);
    }
}
