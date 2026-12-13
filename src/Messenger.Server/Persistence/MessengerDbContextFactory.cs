using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Messenger.Server.Persistence;

public sealed class MessengerDbContextFactory : IDesignTimeDbContextFactory<MessengerDbContext>
{
    private const string DesignConnectionString =
        "Host=localhost;Port=5432;Database=messenger;Username=messenger";

    public MessengerDbContext CreateDbContext(string[] args)
    {
        string connectionString =
            Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
            ?? DesignConnectionString;
        var options = new DbContextOptionsBuilder<MessengerDbContext>()
            .UseNpgsql(connectionString)
            .Options;

        return new MessengerDbContext(options);
    }
}
