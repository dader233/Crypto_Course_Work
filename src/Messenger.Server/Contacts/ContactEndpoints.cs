using System.Security.Claims;
using Messenger.Contracts.Contacts;

namespace Messenger.Server.Contacts;

public static class ContactEndpoints
{
    public static IEndpointRouteBuilder MapContactEndpoints(this IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder group = endpoints.MapGroup("/api/contacts")
            .RequireAuthorization();

        group.MapPost("/requests", SendRequestAsync);
        group.MapGet("/requests/incoming", GetIncomingAsync);
        group.MapGet("/requests/outgoing", GetOutgoingAsync);
        group.MapPost("/requests/{requesterId:guid}/accept", AcceptAsync);
        group.MapPost("/requests/{requesterId:guid}/reject", RejectAsync);
        group.MapGet(string.Empty, GetContactsAsync);
        group.MapDelete("/{contactUserId:guid}", DeleteAsync);
        return endpoints;
    }

    private static async Task<IResult> SendRequestAsync(
        CreateContactRequest request,
        ClaimsPrincipal user,
        ContactService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(user, out Guid currentUserId))
        {
            return Results.Unauthorized();
        }

        ContactResult<ContactResponse> result = await service.SendRequestAsync(
            currentUserId,
            request,
            cancellationToken);

        return result.Status switch
        {
            ContactResultStatus.Success => Results.Created(
                "/api/contacts/requests/outgoing",
                result.Value),
            ContactResultStatus.InvalidInput => Results.BadRequest(
                new { error = result.Error }),
            ContactResultStatus.NotFound => Results.NotFound(
                new { error = result.Error }),
            _ => Results.Conflict(new { error = result.Error })
        };
    }

    private static async Task<IResult> GetIncomingAsync(
        ClaimsPrincipal user,
        ContactService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(user, out Guid currentUserId))
        {
            return Results.Unauthorized();
        }

        return Results.Ok(await service.GetIncomingRequestsAsync(
            currentUserId,
            cancellationToken));
    }

    private static async Task<IResult> GetOutgoingAsync(
        ClaimsPrincipal user,
        ContactService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(user, out Guid currentUserId))
        {
            return Results.Unauthorized();
        }

        return Results.Ok(await service.GetOutgoingRequestsAsync(
            currentUserId,
            cancellationToken));
    }

    private static async Task<IResult> AcceptAsync(
        Guid requesterId,
        ClaimsPrincipal user,
        ContactService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(user, out Guid currentUserId))
        {
            return Results.Unauthorized();
        }

        ContactResult<bool> result = await service.AcceptRequestAsync(
            currentUserId,
            requesterId,
            cancellationToken);
        return ToNoContentResult(result);
    }

    private static async Task<IResult> RejectAsync(
        Guid requesterId,
        ClaimsPrincipal user,
        ContactService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(user, out Guid currentUserId))
        {
            return Results.Unauthorized();
        }

        ContactResult<bool> result = await service.RejectRequestAsync(
            currentUserId,
            requesterId,
            cancellationToken);
        return ToNoContentResult(result);
    }

    private static async Task<IResult> GetContactsAsync(
        ClaimsPrincipal user,
        ContactService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(user, out Guid currentUserId))
        {
            return Results.Unauthorized();
        }

        return Results.Ok(await service.GetContactsAsync(
            currentUserId,
            cancellationToken));
    }

    private static async Task<IResult> DeleteAsync(
        Guid contactUserId,
        ClaimsPrincipal user,
        ContactService service,
        CancellationToken cancellationToken)
    {
        if (!TryGetUserId(user, out Guid currentUserId))
        {
            return Results.Unauthorized();
        }

        ContactResult<bool> result = await service.DeleteContactAsync(
            currentUserId,
            contactUserId,
            cancellationToken);
        return ToNoContentResult(result);
    }

    private static IResult ToNoContentResult(ContactResult<bool> result)
    {
        return result.Status switch
        {
            ContactResultStatus.Success => Results.NoContent(),
            ContactResultStatus.NotFound => Results.NotFound(
                new { error = result.Error }),
            ContactResultStatus.InvalidInput => Results.BadRequest(
                new { error = result.Error }),
            _ => Results.Conflict(new { error = result.Error })
        };
    }

    private static bool TryGetUserId(ClaimsPrincipal user, out Guid userId)
    {
        return Guid.TryParse(
            user.FindFirstValue(ClaimTypes.NameIdentifier),
            out userId);
    }
}
