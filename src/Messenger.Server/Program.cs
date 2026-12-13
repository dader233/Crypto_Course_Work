using Messenger.Server.Persistence;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddConsole();

string connectionString = builder.Configuration.GetConnectionString("Postgres")
    ?? throw new InvalidOperationException(
        "Не задана строка подключения ConnectionStrings:Postgres или переменная ConnectionStrings__Postgres.");

builder.Services.AddDbContext<MessengerDbContext>(
    options => options.UseNpgsql(connectionString));

var app = builder.Build();

const int maximumMigrationAttempts = 5;
TimeSpan migrationRetryDelay = TimeSpan.FromSeconds(2);
bool migrated = false;

for (int attempt = 1; attempt <= maximumMigrationAttempts; attempt++)
{
    try
    {
        await using AsyncServiceScope scope = app.Services.CreateAsyncScope();
        MessengerDbContext database =
            scope.ServiceProvider.GetRequiredService<MessengerDbContext>();
        await database.Database.MigrateAsync();
        migrated = true;
        break;
    }
    catch (Exception exception) when (attempt < maximumMigrationAttempts)
    {
        app.Logger.LogWarning(
            exception,
            "Не удалось применить миграции PostgreSQL. Попытка {Attempt} из {MaximumAttempts}.",
            attempt,
            maximumMigrationAttempts);
        await Task.Delay(migrationRetryDelay);
    }
    catch (Exception exception)
    {
        app.Logger.LogCritical(
            exception,
            "PostgreSQL недоступен или миграции не применились после {MaximumAttempts} попыток.",
            maximumMigrationAttempts);
    }
}

if (!migrated)
{
    Environment.ExitCode = 1;
    return;
}

await app.RunAsync();

public partial class Program;
