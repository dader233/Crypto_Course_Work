using Messenger.Server.Auth;
using Messenger.Server.Contacts;
using Messenger.Server.Persistence;
using Messenger.Server.Rooms;
using Microsoft.EntityFrameworkCore;

namespace Messenger.Server.Tests.Persistence;

public sealed class MessengerDbContextTests
{
    private const string TestConnectionString =
        "Host=localhost;Port=5432;Database=messenger;Username=messenger";

    [Fact]
    public void Context_UsesPostgreSqlProvider()
    {
        using MessengerDbContext context = CreateContext();

        Assert.Equal(
            "Npgsql.EntityFrameworkCore.PostgreSQL",
            context.Database.ProviderName);
    }

    [Fact]
    public void MigrationsAssembly_ContainsInitialBaseline()
    {
        using MessengerDbContext context = CreateContext();

        string[] migrations = context.Database.GetMigrations().ToArray();

        Assert.Contains(
            migrations,
            migration => migration.EndsWith("_InitialCreate", StringComparison.Ordinal));
        Assert.Contains(
            migrations,
            migration => migration.EndsWith("_AddAuthentication", StringComparison.Ordinal));
        Assert.Contains(
            migrations,
            migration => migration.EndsWith("_AddContacts", StringComparison.Ordinal));
        Assert.Contains(
            migrations,
            migration => migration.EndsWith("_AddRooms", StringComparison.Ordinal));
        Assert.Contains(
            migrations,
            migration => migration.EndsWith(
                "_AddRoomCryptoParameters",
                StringComparison.Ordinal));
    }

    [Fact]
    public void Model_ContainsUsersAndSessionsWithoutPlaintextPassword()
    {
        using MessengerDbContext context = CreateContext();

        var userEntity = context.Model.FindEntityType(typeof(UserAccount));
        var sessionEntity = context.Model.FindEntityType(typeof(UserSession));

        Assert.NotNull(userEntity);
        Assert.NotNull(sessionEntity);
        Assert.Equal("users", userEntity.GetTableName());
        Assert.Equal("sessions", sessionEntity.GetTableName());
        Assert.Contains(
            userEntity.GetProperties(),
            property => property.Name == nameof(UserAccount.PasswordHash));
        Assert.DoesNotContain(
            userEntity.GetProperties(),
            property => property.Name.Contains("Plain", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(
            userEntity.GetIndexes(),
            index => index.IsUnique
                && index.Properties.Single().Name == nameof(UserAccount.Login));
        Assert.Contains(
            sessionEntity.GetIndexes(),
            index => index.IsUnique
                && index.Properties.Single().Name == nameof(UserSession.TokenHash));

        var contactEntity = context.Model.FindEntityType(typeof(ContactRelationship));
        Assert.NotNull(contactEntity);
        Assert.Equal("contacts", contactEntity.GetTableName());
        Assert.Equal(2, contactEntity.FindPrimaryKey()!.Properties.Count);

        var roomEntity = context.Model.FindEntityType(typeof(Room));
        Assert.NotNull(roomEntity);
        Assert.Equal("rooms", roomEntity.GetTableName());
        Assert.Equal(2, roomEntity.GetForeignKeys().Count());
        Assert.Contains(
            roomEntity.GetProperties(),
            property => property.Name == nameof(Room.KeySizeBytes));
        Assert.Contains(
            roomEntity.GetProperties(),
            property => property.Name == nameof(Room.Rounds));
    }

    [Fact]
    public void DesignTimeFactory_CreatesConfiguredContext()
    {
        var factory = new MessengerDbContextFactory();

        using MessengerDbContext context = factory.CreateDbContext([]);

        Assert.Equal(
            "Npgsql.EntityFrameworkCore.PostgreSQL",
            context.Database.ProviderName);
    }

    private static MessengerDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<MessengerDbContext>()
            .UseNpgsql(TestConnectionString)
            .Options;
        return new MessengerDbContext(options);
    }
}
