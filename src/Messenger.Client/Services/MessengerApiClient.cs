using System.Net.Http;
using Messenger.Contracts.Contacts;
using Messenger.Contracts.Delivery;
using Messenger.Contracts.Rooms;

namespace Messenger.Client.Services;

public sealed class MessengerApiClient : IMessengerApiClient
{
    private readonly ApiTransport _transport;
    private readonly Func<TimeSpan, CancellationToken, Task> _retryDelay;

    public MessengerApiClient(HttpClient httpClient, Uri? serverAddress = null)
        : this(httpClient, serverAddress, Task.Delay)
    {
    }

    internal MessengerApiClient(
        HttpClient httpClient,
        Uri? serverAddress,
        Func<TimeSpan, CancellationToken, Task> retryDelay)
    {
        _transport = new ApiTransport(httpClient, serverAddress);
        _retryDelay = retryDelay;
    }

    public Task<IReadOnlyList<ContactResponse>> GetContactsAsync(
        string token,
        CancellationToken cancellationToken = default)
    {
        return GetListAsync<ContactResponse>("api/contacts", token, cancellationToken);
    }

    public Task<IReadOnlyList<ContactRequestResponse>> GetIncomingContactRequestsAsync(
        string token,
        CancellationToken cancellationToken = default)
    {
        return GetListAsync<ContactRequestResponse>(
            "api/contacts/requests/incoming",
            token,
            cancellationToken);
    }

    public Task<IReadOnlyList<ContactRequestResponse>> GetOutgoingContactRequestsAsync(
        string token,
        CancellationToken cancellationToken = default)
    {
        return GetListAsync<ContactRequestResponse>(
            "api/contacts/requests/outgoing",
            token,
            cancellationToken);
    }

    public Task<ContactResponse> SendContactRequestAsync(
        string token,
        string login,
        CancellationToken cancellationToken = default)
    {
        return _transport.PostAsync<ContactResponse>(
            "api/contacts/requests",
            token,
            new CreateContactRequest(login),
            cancellationToken);
    }

    public Task AcceptContactRequestAsync(
        string token,
        Guid requesterId,
        CancellationToken cancellationToken = default)
    {
        return _transport.PostAsync(
            $"api/contacts/requests/{requesterId:D}/accept",
            token,
            body: null,
            cancellationToken);
    }

    public Task RejectContactRequestAsync(
        string token,
        Guid requesterId,
        CancellationToken cancellationToken = default)
    {
        return _transport.PostAsync(
            $"api/contacts/requests/{requesterId:D}/reject",
            token,
            body: null,
            cancellationToken);
    }

    public Task DeleteContactAsync(
        string token,
        Guid contactUserId,
        CancellationToken cancellationToken = default)
    {
        return _transport.DeleteAsync(
            $"api/contacts/{contactUserId:D}",
            token,
            cancellationToken);
    }

    public Task<IReadOnlyList<RoomResponse>> GetPendingRoomsAsync(
        string token,
        CancellationToken cancellationToken = default)
    {
        return GetListAsync<RoomResponse>(
            "api/rooms/pending",
            token,
            cancellationToken);
    }

    public Task<IReadOnlyList<RoomResponse>> GetActiveRoomsAsync(
        string token,
        CancellationToken cancellationToken = default)
    {
        return GetListAsync<RoomResponse>(
            "api/rooms/active",
            token,
            cancellationToken);
    }

    public Task<RoomResponse> CreateRoomAsync(
        string token,
        CreateRoomRequest request,
        CancellationToken cancellationToken = default)
    {
        return _transport.PostAsync<RoomResponse>(
            "api/rooms",
            token,
            request,
            cancellationToken);
    }

    public Task<RoomResponse> JoinRoomAsync(
        string token,
        Guid roomId,
        JoinRoomRequest request,
        CancellationToken cancellationToken = default)
    {
        return _transport.PostAsync<RoomResponse>(
            $"api/rooms/{roomId:D}/join",
            token,
            request,
            cancellationToken);
    }

    public Task<RoomResponse> ConnectRoomAsync(
        string token,
        Guid roomId,
        CancellationToken cancellationToken = default)
    {
        return PostRoomActionAsync(
            roomId,
            "connect",
            token,
            cancellationToken);
    }

    public Task<RoomResponse> DisconnectRoomAsync(
        string token,
        Guid roomId,
        CancellationToken cancellationToken = default)
    {
        return PostRoomActionAsync(
            roomId,
            "disconnect",
            token,
            cancellationToken);
    }

    public Task<RoomResponse> CloseRoomAsync(
        string token,
        Guid roomId,
        CancellationToken cancellationToken = default)
    {
        return PostRoomActionAsync(
            roomId,
            "close",
            token,
            cancellationToken);
    }

    public async Task<PublishEncryptedChunkResponse> PublishEncryptedChunkAsync(
        string token,
        Guid roomId,
        PublishEncryptedChunkRequest request,
        CancellationToken cancellationToken = default)
    {
        for (int attempt = 1;
             attempt <= PublishRetryPolicy.MaximumAttempts;
             attempt++)
        {
            try
            {
                return await _transport
                    .PostAsync<PublishEncryptedChunkResponse>(
                        $"api/rooms/{roomId:D}/chunks",
                        token,
                        request,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (ApiException exception) when (
                attempt < PublishRetryPolicy.MaximumAttempts
                && PublishRetryPolicy.IsTransient(exception))
            {
                await _retryDelay(
                        PublishRetryPolicy.GetDelay(attempt),
                        cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        throw new InvalidOperationException(
            "Политика повтора публикации завершилась без результата.");
    }

    private async Task<IReadOnlyList<T>> GetListAsync<T>(
        string path,
        string token,
        CancellationToken cancellationToken)
    {
        List<T> items = await _transport.GetAsync<List<T>>(
            path,
            token,
            cancellationToken).ConfigureAwait(false);
        return items;
    }

    private Task<RoomResponse> PostRoomActionAsync(
        Guid roomId,
        string action,
        string token,
        CancellationToken cancellationToken)
    {
        return _transport.PostAsync<RoomResponse>(
            $"api/rooms/{roomId:D}/{action}",
            token,
            body: null,
            cancellationToken);
    }
}
