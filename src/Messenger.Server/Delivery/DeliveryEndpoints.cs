using System.Security.Claims;
using Messenger.Contracts.Delivery;

namespace Messenger.Server.Delivery;

public static class DeliveryEndpoints
{
    public static IEndpointRouteBuilder MapDeliveryEndpoints(
        this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost(
                "/api/rooms/{roomId:guid}/chunks",
                PublishChunkAsync)
            .RequireAuthorization();
        return endpoints;
    }

    private static async Task<IResult> PublishChunkAsync(
        Guid roomId,
        PublishEncryptedChunkRequest request,
        ClaimsPrincipal user,
        EncryptedDeliveryService service,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(
                user.FindFirstValue(ClaimTypes.NameIdentifier),
                out Guid currentUserId))
        {
            return Results.Unauthorized();
        }

        EncryptedDeliveryResult<PublishEncryptedChunkResponse> result =
            await service.PublishAsync(
                currentUserId,
                roomId,
                request,
                cancellationToken);

        return result.Status switch
        {
            EncryptedDeliveryResultStatus.Success => Results.Accepted(
                value: result.Value),
            EncryptedDeliveryResultStatus.InvalidInput => Results.BadRequest(
                new { error = result.Error }),
            EncryptedDeliveryResultStatus.NotFound => Results.NotFound(
                new { error = result.Error }),
            EncryptedDeliveryResultStatus.Forbidden => Results.Json(
                new { error = result.Error },
                statusCode: StatusCodes.Status403Forbidden),
            EncryptedDeliveryResultStatus.Conflict => Results.Conflict(
                new { error = result.Error }),
            _ => Results.Json(
                new { error = result.Error },
                statusCode: StatusCodes.Status503ServiceUnavailable)
        };
    }
}
