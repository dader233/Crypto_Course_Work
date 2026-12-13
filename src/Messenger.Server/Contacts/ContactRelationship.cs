namespace Messenger.Server.Contacts;

public sealed class ContactRelationship
{
    private ContactRelationship()
    {
    }

    public Guid UserLowId { get; private set; }

    public Guid UserHighId { get; private set; }

    public Guid RequesterId { get; private set; }

    public Guid AddresseeId { get; private set; }

    public ContactRequestStatus Status { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset? AcceptedAtUtc { get; private set; }

    public static ContactRelationship Create(
        Guid requesterId,
        Guid addresseeId,
        DateTimeOffset createdAtUtc)
    {
        if (requesterId == Guid.Empty
            || addresseeId == Guid.Empty
            || requesterId == addresseeId)
        {
            throw new ArgumentException("Нужны два разных ненулевых пользователя.");
        }

        (Guid lowId, Guid highId) = CanonicalPair(requesterId, addresseeId);
        return new ContactRelationship
        {
            UserLowId = lowId,
            UserHighId = highId,
            RequesterId = requesterId,
            AddresseeId = addresseeId,
            Status = ContactRequestStatus.Pending,
            CreatedAtUtc = createdAtUtc
        };
    }

    public static (Guid LowId, Guid HighId) CanonicalPair(Guid first, Guid second)
    {
        return first.CompareTo(second) < 0
            ? (first, second)
            : (second, first);
    }
}
