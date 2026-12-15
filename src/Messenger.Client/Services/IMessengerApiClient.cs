using Messenger.Contracts.Contacts;
using Messenger.Contracts.Delivery;
using Messenger.Contracts.Rooms;

namespace Messenger.Client.Services;

public interface IMessengerApiClient
{
    Task<IReadOnlyList<ContactResponse>> GetContactsAsync(
        string token,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ContactRequestResponse>> GetIncomingContactRequestsAsync(
        string token,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ContactRequestResponse>> GetOutgoingContactRequestsAsync(
        string token,
        CancellationToken cancellationToken = default);

    Task<ContactResponse> SendContactRequestAsync(
        string token,
        string login,
        CancellationToken cancellationToken = default);

    Task AcceptContactRequestAsync(
        string token,
        Guid requesterId,
        CancellationToken cancellationToken = default);

    Task RejectContactRequestAsync(
        string token,
        Guid requesterId,
        CancellationToken cancellationToken = default);

    Task DeleteContactAsync(
        string token,
        Guid contactUserId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<RoomResponse>> GetPendingRoomsAsync(
        string token,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<RoomResponse>> GetActiveRoomsAsync(
        string token,
        CancellationToken cancellationToken = default);

    Task<RoomResponse> CreateRoomAsync(
        string token,
        CreateRoomRequest request,
        CancellationToken cancellationToken = default);

    Task<RoomResponse> JoinRoomAsync(
        string token,
        Guid roomId,
        JoinRoomRequest request,
        CancellationToken cancellationToken = default);

    Task<RoomResponse> ConnectRoomAsync(
        string token,
        Guid roomId,
        CancellationToken cancellationToken = default);

    Task<RoomResponse> DisconnectRoomAsync(
        string token,
        Guid roomId,
        CancellationToken cancellationToken = default);

    Task<RoomResponse> CloseRoomAsync(
        string token,
        Guid roomId,
        CancellationToken cancellationToken = default);

    Task<PublishEncryptedChunkResponse> PublishEncryptedChunkAsync(
        string token,
        Guid roomId,
        PublishEncryptedChunkRequest request,
        CancellationToken cancellationToken = default);
}
