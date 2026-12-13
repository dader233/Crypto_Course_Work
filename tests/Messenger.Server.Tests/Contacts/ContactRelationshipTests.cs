using Messenger.Server.Contacts;

namespace Messenger.Server.Tests.Contacts;

public sealed class ContactRelationshipTests
{
    [Fact]
    public void CanonicalPair_IsIndependentOfRequestDirection()
    {
        Guid first = Guid.Parse("10000000-0000-0000-0000-000000000000");
        Guid second = Guid.Parse("20000000-0000-0000-0000-000000000000");

        var forward = ContactRelationship.CanonicalPair(first, second);
        var reverse = ContactRelationship.CanonicalPair(second, first);

        Assert.Equal(forward, reverse);
        Assert.Equal(first, forward.LowId);
        Assert.Equal(second, forward.HighId);
    }

    [Fact]
    public void Create_StartsAsPendingAndKeepsRequestDirection()
    {
        Guid requester = Guid.NewGuid();
        Guid addressee = Guid.NewGuid();
        DateTimeOffset now = DateTimeOffset.UtcNow;

        ContactRelationship relationship =
            ContactRelationship.Create(requester, addressee, now);

        Assert.Equal(requester, relationship.RequesterId);
        Assert.Equal(addressee, relationship.AddresseeId);
        Assert.Equal(ContactRequestStatus.Pending, relationship.Status);
        Assert.Equal(now, relationship.CreatedAtUtc);
        Assert.Null(relationship.AcceptedAtUtc);
    }

    [Fact]
    public void Create_RejectsSelfRequestAndEmptyUsers()
    {
        Guid userId = Guid.NewGuid();

        Assert.Throws<ArgumentException>(
            () => ContactRelationship.Create(userId, userId, DateTimeOffset.UtcNow));
        Assert.Throws<ArgumentException>(
            () => ContactRelationship.Create(Guid.Empty, userId, DateTimeOffset.UtcNow));
    }
}
