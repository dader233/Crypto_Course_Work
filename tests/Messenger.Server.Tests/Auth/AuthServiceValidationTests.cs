using Messenger.Contracts.Auth;
using Messenger.Server.Auth;
using Messenger.Server.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Messenger.Server.Tests.Auth;

public sealed class AuthServiceValidationTests
{
    private const string TestConnectionString =
        "Host=localhost;Port=5432;Database=messenger;Username=messenger";

    [Fact]
    public async Task RegisterAsync_RejectsInvalidLoginBeforeDatabaseAccess()
    {
        await using MessengerDbContext database = CreateContext();
        var service = new AuthService(database, new PasswordHasher());

        AuthResult<AuthUserResponse> result = await service.RegisterAsync(
            new RegisterRequest("bad login", "StrongPassword1"),
            CancellationToken.None);

        Assert.Equal(AuthResultStatus.InvalidInput, result.Status);
    }

    [Fact]
    public async Task RegisterAsync_RejectsShortPasswordBeforeDatabaseAccess()
    {
        await using MessengerDbContext database = CreateContext();
        var service = new AuthService(database, new PasswordHasher());

        AuthResult<AuthUserResponse> result = await service.RegisterAsync(
            new RegisterRequest("student", "short"),
            CancellationToken.None);

        Assert.Equal(AuthResultStatus.InvalidInput, result.Status);
    }

    [Fact]
    public async Task LoginAsync_RejectsMalformedLoginWithoutDatabaseQuery()
    {
        await using MessengerDbContext database = CreateContext();
        var service = new AuthService(database, new PasswordHasher());

        AuthResult<AuthResponse> result = await service.LoginAsync(
            new LoginRequest("bad login", "StrongPassword1"),
            CancellationToken.None);

        Assert.Equal(AuthResultStatus.InvalidCredentials, result.Status);
    }

    private static MessengerDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<MessengerDbContext>()
            .UseNpgsql(TestConnectionString)
            .Options;
        return new MessengerDbContext(options);
    }
}
