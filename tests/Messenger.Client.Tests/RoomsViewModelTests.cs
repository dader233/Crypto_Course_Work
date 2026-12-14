using Messenger.Client.Services;
using Messenger.Client.Tests.Fakes;
using Messenger.Client.ViewModels;
using Messenger.Contracts.Auth;
using Messenger.Contracts.Contacts;
using Messenger.Contracts.Rooms;

namespace Messenger.Client.Tests;

public sealed class RoomsViewModelTests
{
    [Fact]
    public async Task RefreshCommand_MapsRoomsToContactsAndFormatsState()
    {
        Guid currentUserId = Guid.NewGuid();
        Guid aliceId = Guid.NewGuid();
        Guid bobId = Guid.NewGuid();
        var api = new FakeMessengerApiClient();
        api.Contacts.AddRange(
        [
            new ContactResponse(aliceId, "alice"),
            new ContactResponse(bobId, "bob")
        ]);
        RoomResponse ownRoom = CreateRoom(
            currentUserId,
            aliceId,
            RoomStatus.Active,
            creatorConnected: true,
            partnerConnected: false);
        RoomResponse incomingRoom = CreateRoom(
            bobId,
            currentUserId,
            RoomStatus.Active,
            creatorConnected: true,
            partnerConnected: false,
            algorithm: RoomAlgorithm.Magenta,
            mode: RoomCipherMode.RandomDelta,
            padding: RoomPadding.Iso10126);
        api.ActiveRooms.AddRange([ownRoom, incomingRoom]);
        api.PendingRooms.Add(CreateRoom(
            aliceId,
            currentUserId,
            RoomStatus.Pending,
            creatorConnected: true,
            partnerConnected: false));
        var viewModel = CreateViewModel(api, currentUserId, out _);

        await viewModel.RefreshCommand.ExecuteAsync();

        Assert.Equal(2, viewModel.ActiveRooms.Count);
        RoomItem aliceRoom = Assert.Single(
            viewModel.ActiveRooms,
            room => room.PeerLogin == "alice");
        Assert.True(aliceRoom.IsCurrentUserConnected);
        Assert.True(aliceRoom.CanClose);
        Assert.Contains("RC5 / CBC / PKCS7", aliceRoom.DisplayText);
        Assert.Contains("вы подключены", aliceRoom.DisplayText);

        RoomItem bobRoom = Assert.Single(
            viewModel.ActiveRooms,
            room => room.PeerLogin == "bob");
        Assert.False(bobRoom.IsCurrentUserConnected);
        Assert.False(bobRoom.CanClose);
        Assert.Contains("MAGENTA / Random Delta / ISO 10126", bobRoom.DisplayText);
        Assert.Contains(
            "ожидает подключения",
            Assert.Single(viewModel.PendingRooms));
    }

    [Fact]
    public async Task ConnectAndDisconnectCommands_UseSelectedRoomAndConnectionState()
    {
        Guid currentUserId = Guid.NewGuid();
        Guid bobId = Guid.NewGuid();
        var api = new FakeMessengerApiClient();
        api.Contacts.Add(new ContactResponse(bobId, "bob"));
        RoomResponse room = CreateRoom(
            bobId,
            currentUserId,
            RoomStatus.Active,
            creatorConnected: true,
            partnerConnected: false);
        api.ActiveRooms.Add(room);
        var viewModel = CreateViewModel(api, currentUserId, out _);
        await viewModel.RefreshCommand.ExecuteAsync();
        viewModel.SelectedActiveRoom = viewModel.ActiveRooms[0];

        Assert.True(viewModel.ConnectCommand.CanExecute(null));
        Assert.False(viewModel.DisconnectCommand.CanExecute(null));
        await viewModel.ConnectCommand.ExecuteAsync();
        Assert.Contains($"connect:{room.RoomId:D}", api.Calls);

        viewModel.SelectedActiveRoom = null;
        viewModel.SelectedActiveRoom = viewModel.ActiveRooms[0];
        Assert.False(viewModel.ConnectCommand.CanExecute(null));
        Assert.True(viewModel.DisconnectCommand.CanExecute(null));
        await viewModel.DisconnectCommand.ExecuteAsync();
        Assert.Contains($"disconnect:{room.RoomId:D}", api.Calls);
    }

    [Fact]
    public async Task CloseRoomCommand_IsAvailableOnlyToCreator()
    {
        Guid currentUserId = Guid.NewGuid();
        Guid aliceId = Guid.NewGuid();
        Guid bobId = Guid.NewGuid();
        var api = new FakeMessengerApiClient();
        api.Contacts.AddRange(
        [
            new ContactResponse(aliceId, "alice"),
            new ContactResponse(bobId, "bob")
        ]);
        RoomResponse ownRoom = CreateRoom(
            currentUserId,
            aliceId,
            RoomStatus.Active,
            creatorConnected: true,
            partnerConnected: true);
        RoomResponse foreignRoom = CreateRoom(
            bobId,
            currentUserId,
            RoomStatus.Active,
            creatorConnected: true,
            partnerConnected: true);
        api.ActiveRooms.AddRange([ownRoom, foreignRoom]);
        var viewModel = CreateViewModel(api, currentUserId, out _);
        await viewModel.RefreshCommand.ExecuteAsync();

        viewModel.SelectedActiveRoom = Assert.Single(
            viewModel.ActiveRooms,
            room => room.PeerLogin == "bob");
        Assert.False(viewModel.CloseRoomCommand.CanExecute(null));

        viewModel.SelectedActiveRoom = Assert.Single(
            viewModel.ActiveRooms,
            room => room.PeerLogin == "alice");
        Assert.True(viewModel.CloseRoomCommand.CanExecute(null));
        await viewModel.CloseRoomCommand.ExecuteAsync();
        Assert.Contains($"close:{ownRoom.RoomId:D}", api.Calls);
        Assert.Equal("Комната закрыта.", viewModel.StatusMessage);
    }

    [Fact]
    public async Task LogoutDuringRefresh_DoesNotRestoreOldRooms()
    {
        var completion = new TaskCompletionSource<IReadOnlyList<ContactResponse>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var api = new FakeMessengerApiClient
        {
            GetContactsHandler = _ => completion.Task
        };
        var viewModel = CreateViewModel(api, Guid.NewGuid(), out SessionStore store);

        Task refresh = viewModel.RefreshCommand.ExecuteAsync();
        store.Clear();
        completion.SetResult([]);
        await refresh;

        Assert.Empty(viewModel.ActiveRooms);
        Assert.Empty(viewModel.PendingRooms);
        Assert.Equal(string.Empty, viewModel.AccountLabel);
    }

    [Fact]
    public async Task SuccessfulDisconnect_WhenRefreshFails_PreservesSuccess()
    {
        Guid currentUserId = Guid.NewGuid();
        Guid bobId = Guid.NewGuid();
        var api = new FakeMessengerApiClient
        {
            CurrentUserId = currentUserId
        };
        api.Contacts.Add(new ContactResponse(bobId, "bob"));
        api.ActiveRooms.Add(CreateRoom(
            bobId,
            currentUserId,
            RoomStatus.Active,
            creatorConnected: true,
            partnerConnected: true));
        var viewModel = CreateViewModel(api, currentUserId, out _);
        await viewModel.RefreshCommand.ExecuteAsync();
        api.GetContactsHandler = _ => throw new ApiException(
            statusCode: null,
            "Сеть недоступна.");
        viewModel.SelectedActiveRoom = viewModel.ActiveRooms[0];

        await viewModel.DisconnectCommand.ExecuteAsync();

        Assert.Equal("Вы отключены от комнаты.", viewModel.StatusMessage);
        Assert.Contains("Операция выполнена", viewModel.ErrorMessage);
        Assert.Contains("Сеть недоступна", viewModel.ErrorMessage);
    }

    private static RoomsViewModel CreateViewModel(
        FakeMessengerApiClient api,
        Guid currentUserId,
        out SessionStore sessionStore)
    {
        sessionStore = new SessionStore();
        sessionStore.Set(new AuthResponse(
            "token",
            DateTimeOffset.UtcNow.AddHours(8),
            new AuthUserResponse(currentUserId, "current")));
        api.CurrentUserId = currentUserId;
        return new RoomsViewModel(api, sessionStore);
    }

    private static RoomResponse CreateRoom(
        Guid creatorId,
        Guid partnerId,
        RoomStatus status,
        bool creatorConnected,
        bool partnerConnected,
        RoomAlgorithm algorithm = RoomAlgorithm.Rc5,
        RoomCipherMode mode = RoomCipherMode.Cbc,
        RoomPadding padding = RoomPadding.Pkcs7)
    {
        return new RoomResponse(
            Guid.NewGuid(),
            creatorId,
            partnerId,
            new byte[256],
            status == RoomStatus.Pending ? null : new byte[256],
            algorithm,
            mode,
            padding,
            status,
            creatorConnected,
            partnerConnected,
            DateTimeOffset.UtcNow,
            null,
            null);
    }
}
