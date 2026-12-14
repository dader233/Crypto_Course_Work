using Messenger.Contracts.Contacts;
using Messenger.Server.Contacts;
using Messenger.Server.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Messenger.Server.Tests.Contacts;

public sealed class ContactServiceValidationTests
{
    private const string TestConnectionString =
        "Host=localhost;Port=5432;Database=messenger;Username=messenger";

    [Fact]
    public async Task SendRequestAsync_RejectsInvalidLoginBeforeDatabaseAccess()
    {
        await using MessengerDbContext database = CreateContext();
        var service = new ContactService(database);

        ContactResult<ContactResponse> result = await service.SendRequestAsync(
            Guid.NewGuid(),
            new CreateContactRequest("bad login"),
            CancellationToken.None);

        Assert.Equal(ContactResultStatus.InvalidInput, result.Status);
    }

    private static MessengerDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<MessengerDbContext>()
            .UseNpgsql(TestConnectionString)
            .Options;
        return new MessengerDbContext(options);
    }
}
