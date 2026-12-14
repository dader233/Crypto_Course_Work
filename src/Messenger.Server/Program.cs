using System.Text.Json.Serialization;
using Messenger.Server.Auth;
using Messenger.Server.Broker;
using Messenger.Server.Contacts;
using Messenger.Server.Delivery;
using Messenger.Server.Persistence;
using Messenger.Server.Rooms;
using Messenger.Server.Security;
using Messenger.Server.WebSockets;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddConsole();

string connectionString = builder.Configuration.GetConnectionString("Postgres")
    ?? throw new InvalidOperationException(
        "Не задана строка подключения ConnectionStrings:Postgres или переменная ConnectionStrings__Postgres.");

builder.Services.AddDbContext<MessengerDbContext>(
    options => options.UseNpgsql(connectionString));
builder.Services.AddSingleton<PasswordHasher>();
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<ContactService>();
builder.Services.AddScoped<RoomService>();
builder.Services.Configure<RabbitMqOptions>(
    builder.Configuration.GetSection(RabbitMqOptions.SectionName));
builder.Services.AddSingleton<RabbitMqPublisher>();
builder.Services.AddSingleton<WebSocketConnectionHub>();
builder.Services.AddSingleton<RabbitMqDeliveryConsumer>();
builder.Services.AddScoped<EncryptedDeliveryService>();
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services
    .AddAuthentication(SessionAuthenticationDefaults.Scheme)
    .AddScheme<AuthenticationSchemeOptions, SessionAuthenticationHandler>(
        SessionAuthenticationDefaults.Scheme,
        configureOptions: null);
builder.Services.AddAuthorization();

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

app.UseWebSockets(new WebSocketOptions
{
    KeepAliveInterval = TimeSpan.FromSeconds(30)
});
app.UseAuthentication();
app.UseAuthorization();
app.MapAuthEndpoints();
app.MapContactEndpoints();
app.MapRoomEndpoints();
app.MapDeliveryEndpoints();
app.MapWebSocketEndpoints();

await app.RunAsync();

public partial class Program;
