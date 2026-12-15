using Messenger.Client.Services;
using Messenger.Contracts.Contacts;
using Messenger.Contracts.Delivery;
using Messenger.Contracts.Rooms;

namespace Messenger.Client.Tests.Fakes;

internal sealed class FakeMessengerApiClient : IMessengerApiClient
{
    public List<ContactResponse> Contacts { get; } = [];

    public List<ContactRequestResponse> Incoming { get; } = [];

    public List<ContactRequestResponse> Outgoing { get; } = [];

    public List<RoomResponse> PendingRooms { get; } = [];

    public List<RoomResponse> ActiveRooms { get; } = [];

    public List<string> Calls { get; } = [];

    public List<PublishEncryptedChunkRequest> PublishedChunks { get; } = [];

    public Guid? CurrentUserId { get; set; }

    public Func<string, Task<IReadOnlyList<ContactResponse>>>? GetContactsHandler { get; set; }

    public Func<string, CreateRoomRequest, Task<RoomResponse>>? CreateRoomHandler { get; set; }

    public Func<string, Guid, JoinRoomRequest, Task<RoomResponse>>? JoinRoomHandler { get; set; }

    public Func<
        string,
        Guid,
        PublishEncryptedChunkRequest,
        CancellationToken,
        Task<PublishEncryptedChunkResponse>>? PublishHandler
    { get; set; }

    public Task<IReadOnlyList<ContactResponse>> GetContactsAsync(
        string token,
        CancellationToken cancellationToken = default)
    {
        Calls.Add("contacts");
        return GetContactsHandler is not null
            ? GetContactsHandler(token)
            : Task.FromResult<IReadOnlyList<ContactResponse>>(Contacts.ToArray());
    }

    public Task<IReadOnlyList<ContactRequestResponse>> GetIncomingContactRequestsAsync(
        string token,
        CancellationToken cancellationToken = default)
    {
        Calls.Add("incoming");
        return Task.FromResult<IReadOnlyList<ContactRequestResponse>>(Incoming.ToArray());
    }

    public Task<IReadOnlyList<ContactRequestResponse>> GetOutgoingContactRequestsAsync(
        string token,
        CancellationToken cancellationToken = default)
    {
        Calls.Add("outgoing");
        return Task.FromResult<IReadOnlyList<ContactRequestResponse>>(Outgoing.ToArray());
    }

    public Task<ContactResponse> SendContactRequestAsync(
        string token,
        string login,
        CancellationToken cancellationToken = default)
    {
        Calls.Add($"send:{login}");
        return Task.FromResult(new ContactResponse(Guid.NewGuid(), login));
    }

    public Task AcceptContactRequestAsync(
        string token,
        Guid requesterId,
        CancellationToken cancellationToken = default)
    {
        Calls.Add($"accept:{requesterId:D}");
        return Task.CompletedTask;
    }

    public Task RejectContactRequestAsync(
        string token,
        Guid requesterId,
        CancellationToken cancellationToken = default)
    {
        Calls.Add($"reject:{requesterId:D}");
        return Task.CompletedTask;
    }

    public Task DeleteContactAsync(
        string token,
        Guid contactUserId,
        CancellationToken cancellationToken = default)
    {
        Calls.Add($"delete:{contactUserId:D}");
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<RoomResponse>> GetPendingRoomsAsync(
        string token,
        CancellationToken cancellationToken = default)
    {
        Calls.Add("pending");
        return Task.FromResult<IReadOnlyList<RoomResponse>>(PendingRooms.ToArray());
    }

    public Task<IReadOnlyList<RoomResponse>> GetActiveRoomsAsync(
        string token,
        CancellationToken cancellationToken = default)
    {
        Calls.Add("active");
        return Task.FromResult<IReadOnlyList<RoomResponse>>(ActiveRooms.ToArray());
    }

    public Task<RoomResponse> CreateRoomAsync(
        string token,
        CreateRoomRequest request,
        CancellationToken cancellationToken = default)
    {
        Calls.Add("create-room");
        return CreateRoomHandler is not null
            ? CreateRoomHandler(token, request)
            : Task.FromResult(new RoomResponse(
                Guid.NewGuid(),
                CurrentUserId ?? Guid.NewGuid(),
                request.PartnerId,
                request.CreatorPublicKey,
                null,
                request.Algorithm,
                request.Mode,
                request.Padding,
                RoomStatus.Pending,
                CreatorConnected: true,
                PartnerConnected: false,
                DateTimeOffset.UtcNow,
                null,
                null));
    }

    public Task<RoomResponse> JoinRoomAsync(
        string token,
        Guid roomId,
        JoinRoomRequest request,
        CancellationToken cancellationToken = default)
    {
        Calls.Add($"join-room:{roomId:D}");
        return JoinRoomHandler is not null
            ? JoinRoomHandler(token, roomId, request)
            : throw new InvalidOperationException(
                "Для теста не настроен JoinRoomHandler.");
    }

    public Task<RoomResponse> ConnectRoomAsync(
        string token,
        Guid roomId,
        CancellationToken cancellationToken = default)
    {
        Calls.Add($"connect:{roomId:D}");
        return Task.FromResult(SetConnected(roomId, connected: true));
    }

    public Task<RoomResponse> DisconnectRoomAsync(
        string token,
        Guid roomId,
        CancellationToken cancellationToken = default)
    {
        Calls.Add($"disconnect:{roomId:D}");
        return Task.FromResult(SetConnected(roomId, connected: false));
    }

    public Task<RoomResponse> CloseRoomAsync(
        string token,
        Guid roomId,
        CancellationToken cancellationToken = default)
    {
        Calls.Add($"close:{roomId:D}");
        RoomResponse room = ActiveRooms.Single(item => item.RoomId == roomId);
        ActiveRooms.Remove(room);
        return Task.FromResult(room);
    }

    public async Task<PublishEncryptedChunkResponse> PublishEncryptedChunkAsync(
        string token,
        Guid roomId,
        PublishEncryptedChunkRequest request,
        CancellationToken cancellationToken = default)
    {
        Calls.Add($"publish:{roomId:D}");
        if (PublishHandler is not null)
        {
            return await PublishHandler(
                token,
                roomId,
                request,
                cancellationToken);
        }

        PublishedChunks.Add(request);
        return new PublishEncryptedChunkResponse(
            request.MessageId,
            "queued");
    }

    private RoomResponse SetConnected(Guid roomId, bool connected)
    {
        int index = ActiveRooms.FindIndex(room => room.RoomId == roomId);
        RoomResponse room = ActiveRooms[index];
        ActiveRooms[index] = room with
        {
            CreatorConnected = room.CreatorId == CurrentUserId
                ? connected
                : room.CreatorConnected,
            PartnerConnected = room.PartnerId == CurrentUserId
                ? connected
                : room.PartnerConnected
        };
        return ActiveRooms[index];
    }
}
