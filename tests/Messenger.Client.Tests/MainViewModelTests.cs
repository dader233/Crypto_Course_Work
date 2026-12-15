using Messenger.Client.Services;
using Messenger.Client.Tests.Fakes;
using Messenger.Client.ViewModels;
using Messenger.Contracts.Auth;
using Messenger.Contracts.Contacts;
using Messenger.Contracts.Rooms;

namespace Messenger.Client.Tests;

public sealed class MainViewModelTests
{
    [Fact]
    public async Task Login_ShowsRoomsAndLoadsCurrentUserRooms()
    {
        Guid userId = Guid.NewGuid();
        Guid peerId = Guid.NewGuid();
        var sessionStore = new SessionStore();
        var auth = new FakeAuthApiClient(userId);
        var api = new FakeMessengerApiClient { CurrentUserId = userId };
        api.Contacts.Add(new ContactResponse(peerId, "alice"));
        api.ActiveRooms.Add(CreateRoom(userId, peerId));
        var viewModel = new MainViewModel(
            auth,
            api,
            sessionStore,
            new RoomCryptoService(api));
        viewModel.Auth.Login = "current";
        viewModel.Auth.Password = "StrongPassword1";

        await viewModel.Auth.LoginCommand.ExecuteAsync();
        await WaitUntilAsync(() => viewModel.Rooms.ActiveRooms.Count == 1);

        Assert.True(viewModel.IsRoomsVisible);
        Assert.False(viewModel.IsAuthVisible);
        Assert.Contains("current", viewModel.Rooms.AccountLabel);
        Assert.Equal("alice", viewModel.Rooms.ActiveRooms[0].PeerLogin);
    }

    [Fact]
    public async Task Navigation_ShowsContactsThenReturnsToRooms()
    {
        Guid userId = Guid.NewGuid();
        var sessionStore = new SessionStore();
        var auth = new FakeAuthApiClient(userId);
        var api = new FakeMessengerApiClient { CurrentUserId = userId };
        api.Contacts.Add(new ContactResponse(Guid.NewGuid(), "alice"));
        var viewModel = new MainViewModel(
            auth,
            api,
            sessionStore,
            new RoomCryptoService(api));
        viewModel.Auth.Login = "current";
        viewModel.Auth.Password = "StrongPassword1";
        await viewModel.Auth.LoginCommand.ExecuteAsync();

        viewModel.ShowContactsCommand.Execute(null);
        await WaitUntilAsync(() => viewModel.Contacts.Contacts.Count == 1);

        Assert.True(viewModel.IsContactsVisible);
        Assert.False(viewModel.IsRoomsVisible);
        Assert.Equal("alice", viewModel.Contacts.Contacts[0].Login);

        viewModel.ShowRoomsCommand.Execute(null);

        Assert.True(viewModel.IsRoomsVisible);
        Assert.False(viewModel.IsContactsVisible);
    }

    [Fact]
    public async Task Logout_ClearsPreviousUserDataAndReturnsToAuth()
    {
        Guid userId = Guid.NewGuid();
        var sessionStore = new SessionStore();
        var auth = new FakeAuthApiClient(userId);
        var api = new FakeMessengerApiClient { CurrentUserId = userId };
        api.Contacts.Add(new ContactResponse(Guid.NewGuid(), "alice"));
        api.ActiveRooms.Add(CreateRoom(userId, api.Contacts[0].UserId));
        var viewModel = new MainViewModel(
            auth,
            api,
            sessionStore,
            new RoomCryptoService(api));
        viewModel.Auth.Login = "current";
        viewModel.Auth.Password = "StrongPassword1";
        await viewModel.Auth.LoginCommand.ExecuteAsync();
        await WaitUntilAsync(() => viewModel.Rooms.ActiveRooms.Count == 1);
        viewModel.ShowContactsCommand.Execute(null);
        await WaitUntilAsync(() => viewModel.Contacts.Contacts.Count == 1);

        await viewModel.Auth.LogoutCommand.ExecuteAsync();

        Assert.True(viewModel.IsAuthVisible);
        Assert.False(viewModel.IsRoomsVisible);
        Assert.False(viewModel.IsContactsVisible);
        Assert.Empty(viewModel.Rooms.ActiveRooms);
        Assert.Empty(viewModel.Contacts.Contacts);
        Assert.True(auth.LogoutCalls == 1);
    }

    [Fact]
    public async Task RapidUserSwitch_RefreshesRoomsForNewUserAfterOldRequestEnds()
    {
        Guid oldUserId = Guid.NewGuid();
        Guid newUserId = Guid.NewGuid();
        Guid newPeerId = Guid.NewGuid();
        var oldRequest = new TaskCompletionSource<IReadOnlyList<ContactResponse>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        int contactsCalls = 0;
        var sessionStore = new SessionStore();
        var auth = new FakeAuthApiClient(oldUserId);
        var api = new FakeMessengerApiClient { CurrentUserId = oldUserId };
        api.GetContactsHandler = _ => Interlocked.Increment(ref contactsCalls) == 1
            ? oldRequest.Task
            : Task.FromResult<IReadOnlyList<ContactResponse>>(api.Contacts.ToArray());
        var viewModel = new MainViewModel(
            auth,
            api,
            sessionStore,
            new RoomCryptoService(api));
        viewModel.Auth.Login = "old";
        viewModel.Auth.Password = "StrongPassword1";
        await viewModel.Auth.LoginCommand.ExecuteAsync();
        await WaitUntilAsync(() => viewModel.Rooms.IsBusy);

        await viewModel.Auth.LogoutCommand.ExecuteAsync();
        api.CurrentUserId = newUserId;
        api.Contacts.Clear();
        api.Contacts.Add(new ContactResponse(newPeerId, "new-peer"));
        api.ActiveRooms.Clear();
        api.ActiveRooms.Add(CreateRoom(newUserId, newPeerId));
        auth.UserId = newUserId;
        viewModel.Auth.Login = "new";
        viewModel.Auth.Password = "StrongPassword1";
        await viewModel.Auth.LoginCommand.ExecuteAsync();
        oldRequest.SetResult([]);

        await WaitUntilAsync(() =>
            viewModel.Rooms.ActiveRooms.Any(room => room.PeerLogin == "new-peer"));

        Assert.Single(viewModel.Rooms.ActiveRooms);
        Assert.Equal("new-peer", viewModel.Rooms.ActiveRooms[0].PeerLogin);
    }

    private static async Task WaitUntilAsync(
        Func<bool> condition,
        int timeoutMilliseconds = 10000)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMilliseconds);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.True(condition(), "Условие не выполнилось за отведённое время.");
    }

    private static RoomResponse CreateRoom(Guid creatorId, Guid partnerId)
    {
        return new RoomResponse(
            Guid.NewGuid(),
            creatorId,
            partnerId,
            new byte[256],
            new byte[256],
            RoomAlgorithm.Rc5,
            RoomCipherMode.Cbc,
            RoomPadding.Pkcs7,
            RoomStatus.Active,
            CreatorConnected: true,
            PartnerConnected: true,
            DateTimeOffset.UtcNow,
            null,
            null);
    }

    private sealed class FakeAuthApiClient(Guid userId) : IAuthApiClient
    {
        public Guid UserId { get; set; } = userId;

        public int LogoutCalls { get; private set; }

        public Task<AuthUserResponse> RegisterAsync(
            string login,
            string password,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new AuthUserResponse(UserId, login));
        }

        public Task<AuthResponse> LoginAsync(
            string login,
            string password,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new AuthResponse(
                $"token-{UserId:D}",
                DateTimeOffset.UtcNow.AddHours(8),
                new AuthUserResponse(UserId, login)));
        }

        public Task<AuthUserResponse> GetCurrentUserAsync(
            string token,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new AuthUserResponse(UserId, "current"));
        }

        public Task LogoutAsync(
            string token,
            CancellationToken cancellationToken = default)
        {
            LogoutCalls++;
            return Task.CompletedTask;
        }
    }
}
