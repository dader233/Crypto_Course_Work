using System.Security.Claims;
using Messenger.Contracts.Auth;
using Messenger.Server.Security;
using Messenger.Server.WebSockets;

namespace Messenger.Server.Auth;

public static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder group = endpoints.MapGroup("/api/auth");

        group.MapPost("/register", RegisterAsync);
        group.MapPost("/login", LoginAsync);
        group.MapPost("/logout", LogoutAsync).RequireAuthorization();
        group.MapGet("/me", GetCurrentUser).RequireAuthorization();
        return endpoints;
    }

    private static async Task<IResult> RegisterAsync(
        RegisterRequest request,
        AuthService authService,
        CancellationToken cancellationToken)
    {
        AuthResult<AuthUserResponse> result = await authService.RegisterAsync(
            request,
            cancellationToken);

        return result.Status switch
        {
            AuthResultStatus.Success => Results.Created(
                "/api/auth/me",
                result.Value),
            AuthResultStatus.DuplicateLogin => Results.Conflict(
                new { error = result.Error }),
            _ => Results.BadRequest(new { error = result.Error })
        };
    }

    private static async Task<IResult> LoginAsync(
        LoginRequest request,
        AuthService authService,
        CancellationToken cancellationToken)
    {
        AuthResult<AuthResponse> result = await authService.LoginAsync(
            request,
            cancellationToken);

        return result.Status switch
        {
            AuthResultStatus.Success => Results.Ok(result.Value),
            _ => Results.Json(
                new { error = result.Error },
                statusCode: StatusCodes.Status401Unauthorized)
        };
    }

    private static async Task<IResult> LogoutAsync(
        ClaimsPrincipal user,
        AuthService authService,
        WebSocketConnectionHub connectionHub,
        CancellationToken cancellationToken)
    {
        string? sessionValue = user.FindFirstValue(
            SessionAuthenticationDefaults.SessionIdClaim);
        if (!Guid.TryParse(sessionValue, out Guid sessionId))
        {
            return Results.Unauthorized();
        }

        await authService.RevokeSessionAsync(sessionId, cancellationToken);
        connectionHub.CloseSession(sessionId);
        return Results.NoContent();
    }

    private static IResult GetCurrentUser(ClaimsPrincipal user)
    {
        string? userIdValue = user.FindFirstValue(ClaimTypes.NameIdentifier);
        string? login = user.Identity?.Name;

        if (!Guid.TryParse(userIdValue, out Guid userId)
            || string.IsNullOrWhiteSpace(login))
        {
            return Results.Unauthorized();
        }

        return Results.Ok(new AuthUserResponse(userId, login));
    }
}
