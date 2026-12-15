using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Messenger.Client.LocalStorage;

internal sealed class LocalHistoryDbContextFactory
    : IDesignTimeDbContextFactory<LocalHistoryDbContext>
{
    public LocalHistoryDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<LocalHistoryDbContext>()
            .UseSqlite("Data Source=history.design.db")
            .Options;
        return new LocalHistoryDbContext(options);
    }
}
