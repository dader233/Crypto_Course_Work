using System.Globalization;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Messenger.Server.Auth;
using Messenger.Server.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Messenger.Server.Security;

public sealed class SessionAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IServiceScopeFactory scopeFactory)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    private const string BearerPrefix = "Bearer ";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string? authorization = Request.Headers.Authorization.FirstOrDefault();
        if (authorization is null
            || !authorization.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return AuthenticateResult.NoResult();
        }

        string token = authorization[BearerPrefix.Length..].Trim();
        if (!SessionTokens.IsValidFormat(token))
        {
            return AuthenticateResult.Fail("Invalid session token.");
        }

        string tokenHash = SessionTokens.Hash(token);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        MessengerDbContext database =
            scope.ServiceProvider.GetRequiredService<MessengerDbContext>();
        var session = await database.Sessions
            .AsNoTracking()
            .Where(item =>
                item.TokenHash == tokenHash
                && item.RevokedAtUtc == null
                && item.ExpiresAtUtc > now)
            .Select(item => new
            {
                item.Id,
                item.UserId,
                item.ExpiresAtUtc,
                Login = item.User.Login
            })
            .SingleOrDefaultAsync(Context.RequestAborted);

        if (session is null)
        {
            return AuthenticateResult.Fail("Session is invalid or expired.");
        }

        Claim[] claims =
        [
            new(ClaimTypes.NameIdentifier, session.UserId.ToString()),
            new(ClaimTypes.Name, session.Login),
            new(SessionAuthenticationDefaults.SessionIdClaim, session.Id.ToString()),
            new(
                SessionAuthenticationDefaults.ExpiresAtUtcClaim,
                session.ExpiresAtUtc.ToString("O", CultureInfo.InvariantCulture))
        ];
        var identity = new ClaimsIdentity(claims, Scheme.Name);
        var principal = new ClaimsPrincipal(identity);
        var ticket = new AuthenticationTicket(principal, Scheme.Name);
        return AuthenticateResult.Success(ticket);
    }
}
