using Messenger.Contracts.Auth;
using Messenger.Server.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Messenger.Server.Auth;

public sealed class AuthService(
    MessengerDbContext database,
    PasswordHasher passwordHasher)
{
    public const int MinimumPasswordLength = 8;
    public const int MaximumPasswordLength = 128;

    private static readonly PasswordHashResult DummyPassword =
        new PasswordHasher().Hash("dummy-password-not-used-for-login");

    public async Task<AuthResult<AuthUserResponse>> RegisterAsync(
        RegisterRequest request,
        CancellationToken cancellationToken)
    {
        if (!LoginRules.TryNormalize(request.Login, out string login))
        {
            return InvalidInput<AuthUserResponse>(
                $"Логин должен содержать {LoginRules.MinimumLength}–{LoginRules.MaximumLength} латинских букв, цифр, точек, дефисов или подчёркиваний.");
        }

        if (!IsValidPassword(request.Password))
        {
            return InvalidInput<AuthUserResponse>(
                $"Пароль должен содержать от {MinimumPasswordLength} до {MaximumPasswordLength} символов.");
        }

        if (await database.Users.AnyAsync(
                user => user.Login == login,
                cancellationToken))
        {
            return DuplicateLogin();
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        PasswordHashResult password = passwordHasher.Hash(request.Password);
        UserAccount account = UserAccount.Create(
            login,
            password.Hash,
            password.Salt,
            password.Iterations,
            now);
        database.Users.Add(account);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            database.Entry(account).State = EntityState.Detached;
            return DuplicateLogin();
        }

        return new AuthResult<AuthUserResponse>(
            AuthResultStatus.Success,
            new AuthUserResponse(account.Id, account.Login));
    }

    public async Task<AuthResult<AuthResponse>> LoginAsync(
        LoginRequest request,
        CancellationToken cancellationToken)
    {
        if (!LoginRules.TryNormalize(request.Login, out string login)
            || string.IsNullOrEmpty(request.Password))
        {
            return InvalidCredentials<AuthResponse>();
        }

        UserAccount? account = await database.Users
            .AsNoTracking()
            .SingleOrDefaultAsync(user => user.Login == login, cancellationToken);

        if (account is null)
        {
            PasswordHashResult dummy = DummyPassword;
            _ = passwordHasher.Verify(
                request.Password,
                dummy.Hash,
                dummy.Salt,
                dummy.Iterations);
            return InvalidCredentials<AuthResponse>();
        }

        if (!passwordHasher.Verify(
                request.Password,
                account.PasswordHash,
                account.PasswordSalt,
                account.PasswordIterations))
        {
            return InvalidCredentials<AuthResponse>();
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        DateTimeOffset expiresAtUtc = now.AddHours(SessionTokens.DefaultLifetimeHours);
        IssuedSessionToken token = SessionTokens.Issue();
        UserSession session = UserSession.Create(
            account.Id,
            token.Hash,
            now,
            expiresAtUtc);

        database.Sessions.Add(session);
        await database.SaveChangesAsync(cancellationToken);

        return new AuthResult<AuthResponse>(
            AuthResultStatus.Success,
            new AuthResponse(
                token.Value,
                expiresAtUtc,
                new AuthUserResponse(account.Id, account.Login)));
    }

    public async Task<bool> RevokeSessionAsync(
        Guid sessionId,
        CancellationToken cancellationToken)
    {
        UserSession? session = await database.Sessions
            .SingleOrDefaultAsync(item => item.Id == sessionId, cancellationToken);

        if (session is null)
        {
            return false;
        }

        session.Revoke(DateTimeOffset.UtcNow);
        await database.SaveChangesAsync(cancellationToken);
        return true;
    }

    private static bool IsValidPassword(string? password)
    {
        return !string.IsNullOrEmpty(password)
            && password.Length is >= MinimumPasswordLength and <= MaximumPasswordLength;
    }

    private static bool IsUniqueViolation(DbUpdateException exception)
    {
        return exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation
        };
    }

    private static AuthResult<AuthUserResponse> DuplicateLogin()
    {
        return new AuthResult<AuthUserResponse>(
            AuthResultStatus.DuplicateLogin,
            default,
            "Пользователь с таким логином уже существует.");
    }

    private static AuthResult<T> InvalidInput<T>(string error)
    {
        return new AuthResult<T>(AuthResultStatus.InvalidInput, default, error);
    }

    private static AuthResult<T> InvalidCredentials<T>()
    {
        return new AuthResult<T>(
            AuthResultStatus.InvalidCredentials,
            default,
            "Неверный логин или пароль.");
    }
}
