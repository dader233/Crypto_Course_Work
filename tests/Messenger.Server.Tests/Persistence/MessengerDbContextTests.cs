using Messenger.Server.Persistence;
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
