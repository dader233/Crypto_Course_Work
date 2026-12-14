using System.Security.Claims;
using Messenger.Contracts.Rooms;

namespace Messenger.Server.Rooms;

public static class RoomEndpoints
{
    public static IEndpointRouteBuilder MapRoomEndpoints(this IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder group = endpoints.MapGroup("/api/rooms")
            .RequireAuthorization();

        group.MapPost(string.Empty, CreateAsync);
        group.MapGet("/pending", GetPendingAsync);
        group.MapGet("/active", GetActiveAsync);
        group.MapPost("/{roomId:guid}/join", JoinAsync);
        group.MapPost("/{roomId:guid}/connect", ConnectAsync);
        group.MapPost("/{roomId:guid}/disconnect", DisconnectAsync);
        group.MapPost("/{roomId:guid}/close", CloseAsync);
        return endpoints;
    }

    private static async Task<IResult> CreateAsync(
        CreateRoomRequest request,
        ClaimsPrincipal user,
        RoomService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(user, out Guid currentUserId))
        {
            return Results.Unauthorized();
        }

        RoomResult<RoomResponse> result = await service.CreateAsync(
            currentUserId,
            request,
            cancellationToken);
        return result.Status == RoomResultStatus.Success
            ? Results.Created("/api/rooms/active", result.Value)
            : ToErrorResult(result);
    }

    private static async Task<IResult> GetPendingAsync(
        ClaimsPrincipal user,
        RoomService service,
        CancellationToken cancellationToken)
    {
        return TryGetUserId(user, out Guid currentUserId)
            ? Results.Ok(await service.GetPendingAsync(currentUserId, cancellationToken))
            : Results.Unauthorized();
    }

    private static async Task<IResult> GetActiveAsync(
        ClaimsPrincipal user,
        RoomService service,
        CancellationToken cancellationToken)
    {
        return TryGetUserId(user, out Guid currentUserId)
            ? Results.Ok(await service.GetActiveAsync(currentUserId, cancellationToken))
            : Results.Unauthorized();
    }

    private static async Task<IResult> JoinAsync(
        Guid roomId,
        JoinRoomRequest request,
        ClaimsPrincipal user,
        RoomService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(user, out Guid currentUserId))
        {
            return Results.Unauthorized();
        }

        RoomResult<RoomResponse> result = await service.JoinAsync(
            currentUserId,
            roomId,
            request,
            cancellationToken);
        return ToRoomResult(result);
    }

    private static Task<IResult> ConnectAsync(
        Guid roomId,
        ClaimsPrincipal user,
        RoomService service,
        CancellationToken cancellationToken)
    {
        return SetConnectedAsync(
            roomId,
            user,
            service,
            connect: true,
            cancellationToken);
    }

    private static Task<IResult> DisconnectAsync(
        Guid roomId,
        ClaimsPrincipal user,
        RoomService service,
        CancellationToken cancellationToken)
    {
        return SetConnectedAsync(
            roomId,
            user,
            service,
            connect: false,
            cancellationToken);
    }

    private static async Task<IResult> CloseAsync(
        Guid roomId,
        ClaimsPrincipal user,
        RoomService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(user, out Guid currentUserId))
        {
            return Results.Unauthorized();
        }

        return ToRoomResult(await service.CloseAsync(
            currentUserId,
            roomId,
            cancellationToken));
    }

    private static async Task<IResult> SetConnectedAsync(
        Guid roomId,
        ClaimsPrincipal user,
        RoomService service,
        bool connect,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(user, out Guid currentUserId))
        {
            return Results.Unauthorized();
        }

        RoomResult<RoomResponse> result = connect
            ? await service.ConnectAsync(currentUserId, roomId, cancellationToken)
            : await service.DisconnectAsync(currentUserId, roomId, cancellationToken);
        return ToRoomResult(result);
    }

    private static IResult ToRoomResult(RoomResult<RoomResponse> result)
    {
        return result.Status == RoomResultStatus.Success
            ? Results.Ok(result.Value)
            : ToErrorResult(result);
    }

    private static IResult ToErrorResult(RoomResult<RoomResponse> result)
    {
        return result.Status switch
        {
            RoomResultStatus.InvalidInput => Results.BadRequest(
                new { error = result.Error }),
            RoomResultStatus.NotFound => Results.NotFound(
                new { error = result.Error }),
            RoomResultStatus.Conflict => Results.Conflict(
                new { error = result.Error }),
            RoomResultStatus.Forbidden => Results.Json(
                new { error = result.Error },
                statusCode: StatusCodes.Status403Forbidden),
            RoomResultStatus.Unavailable => Results.Json(
                new { error = result.Error },
                statusCode: StatusCodes.Status503ServiceUnavailable),
            _ => Results.BadRequest(new { error = result.Error })
        };
    }

    private static bool TryGetUserId(ClaimsPrincipal user, out Guid userId)
    {
        return Guid.TryParse(
            user.FindFirstValue(ClaimTypes.NameIdentifier),
            out userId);
    }
}
