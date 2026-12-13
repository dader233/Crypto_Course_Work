using Microsoft.EntityFrameworkCore;

namespace Messenger.Server.Persistence;

public sealed class MessengerDbContext(DbContextOptions<MessengerDbContext> options)
    : DbContext(options)
{
}
