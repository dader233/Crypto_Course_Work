using Messenger.Client.Services;
using Messenger.Client.Tests.Fakes;
using Messenger.Client.ViewModels;
using Messenger.Contracts.Auth;
using Messenger.Contracts.Contacts;
using Messenger.Contracts.Delivery;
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
            Assert.Single(viewModel.PendingRooms).DisplayText);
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
        viewModel.SelectedActiveRoom = viewModel.ActiveRooms[0];
        viewModel.MessageText = "text";
        Assert.False(viewModel.SendTextCommand.CanExecute(null));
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

    [Fact]
    public async Task CreateJoinAndSendText_UsesDhKeyAndEncryptedRequest()
    {
        Guid creatorId = Guid.NewGuid();
        Guid partnerId = Guid.NewGuid();
        RoomResponse? created = null;
        var api = new FakeMessengerApiClient();
        api.Contacts.AddRange(
        [
            new ContactResponse(creatorId, "creator"),
            new ContactResponse(partnerId, "partner")
        ]);
        api.CreateRoomHandler = (_, request) =>
        {
            created = new RoomResponse(
                Guid.NewGuid(),
                creatorId,
                partnerId,
                request.CreatorPublicKey.ToArray(),
                null,
                request.Algorithm,
                request.Mode,
                request.Padding,
                RoomStatus.Pending,
                CreatorConnected: true,
                PartnerConnected: false,
                DateTimeOffset.UtcNow,
                null,
                null,
                request.KeySizeBytes,
                request.Rounds);
            api.PendingRooms.Add(created);
            return Task.FromResult(created);
        };
        api.JoinRoomHandler = (_, _, request) =>
        {
            RoomResponse active = created! with
            {
                PartnerPublicKey = request.PartnerPublicKey.ToArray(),
                Status = RoomStatus.Active,
                PartnerConnected = true,
                ActivatedAtUtc = DateTimeOffset.UtcNow
            };
            api.PendingRooms.Remove(created!);
            api.ActiveRooms.Add(active);
            return Task.FromResult(active);
        };
        var creatorStore = CreateSessionStore(creatorId, "creator");
        var partnerStore = CreateSessionStore(partnerId, "partner");
        string selectedFile = Path.Combine(
            Path.GetTempPath(),
            $"messenger-room-file-{Guid.NewGuid():N}.txt");
        byte[] fileContent = Enumerable.Range(0, 150)
            .Select(value => (byte)value)
            .ToArray();
        await File.WriteAllBytesAsync(selectedFile, fileContent);
        using var creatorCrypto = new RoomCryptoService(api);
        using var partnerCrypto = new RoomCryptoService(api);
        var creatorVm = new RoomsViewModel(
            api,
            creatorStore,
            creatorCrypto,
            pickFile: () => selectedFile);
        var partnerVm = new RoomsViewModel(api, partnerStore, partnerCrypto);
        await creatorVm.RefreshCommand.ExecuteAsync();
        creatorVm.SelectedPartner = creatorVm.AcceptedContacts.Single(
            item => item.Login == "partner");

        await creatorVm.CreateRoomCommand.ExecuteAsync();

        Assert.Contains("создана", creatorVm.StatusMessage);
        Assert.Single(creatorVm.PendingRooms);
        Assert.False(creatorCrypto.HasSessionKey(created!.RoomId));

        await partnerVm.RefreshCommand.ExecuteAsync();
        partnerVm.SelectedPendingRoom = Assert.Single(partnerVm.PendingRooms);
        await partnerVm.JoinRoomCommand.ExecuteAsync();

        Assert.Contains("Сеансовый ключ согласован", partnerVm.StatusMessage);
        Assert.True(partnerCrypto.HasSessionKey(created.RoomId));

        await creatorVm.RefreshCommand.ExecuteAsync();
        RoomItem creatorRoom = Assert.Single(creatorVm.ActiveRooms);
        Assert.True(creatorRoom.HasSessionKey);
        Assert.True(creatorCrypto.HasSessionKey(created.RoomId));

        const string message = "Зашифрованный текст 17";
        creatorVm.SelectedActiveRoom = creatorRoom;
        creatorVm.MessageText = message;
        await creatorVm.SendTextCommand.ExecuteAsync();

        PublishEncryptedChunkRequest request = Assert.Single(api.PublishedChunks);
        Assert.Equal(EncryptedPayloadKind.Text, request.Kind);
        Assert.Equal(message, partnerCrypto.DecryptText(
            created.RoomId,
            created.Algorithm,
            created.Mode,
            created.Padding,
            request.InitializationVector,
            request.Delta ?? [],
            request.Ciphertext));
        Assert.Equal(string.Empty, creatorVm.MessageText);
        Assert.Equal("Сообщение зашифровано и отправлено.", creatorVm.StatusMessage);

        try
        {
            await creatorVm.AttachFileCommand.ExecuteAsync();

            Assert.False(creatorVm.IsFileTransferActive);
            Assert.Equal(1, creatorVm.FileProgressMaximum);
            Assert.Equal(1, creatorVm.FileProgressValue);
            Assert.Contains("Файл отправлен", creatorVm.StatusMessage);
            PublishEncryptedChunkRequest fileRequest = api.PublishedChunks[^1];
            Assert.Equal(EncryptedPayloadKind.FileChunk, fileRequest.Kind);
            FileChunkPayload filePayload = partnerCrypto.DecryptFileChunk(
                created.RoomId,
                created.Algorithm,
                created.Mode,
                created.Padding,
                created.Rounds,
                fileRequest.InitializationVector,
                fileRequest.Delta ?? [],
                fileRequest.Ciphertext);
            try
            {
                Assert.Equal(fileContent, filePayload.Data);
                Assert.Equal("text/plain", filePayload.ContentType);
                Assert.StartsWith("messenger-room-file-", filePayload.FileName);
            }
            finally
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(
                    filePayload.Data);
            }
        }
        finally
        {
            File.Delete(selectedFile);
        }

        await creatorVm.CloseRoomCommand.ExecuteAsync();
        Assert.False(creatorCrypto.HasSessionKey(created.RoomId));
        await partnerVm.RefreshCommand.ExecuteAsync();
        Assert.False(partnerCrypto.HasSessionKey(created.RoomId));
        Assert.Empty(partnerVm.ActiveRooms);
    }

    [Fact]
    public async Task SendText_WithoutSessionKey_ShowsSafeError()
    {
        Guid userId = Guid.NewGuid();
        var api = new FakeMessengerApiClient { CurrentUserId = userId };
        api.ActiveRooms.Add(CreateRoom(
            userId,
            Guid.NewGuid(),
            RoomStatus.Active,
            creatorConnected: true,
            partnerConnected: true));
        var viewModel = CreateViewModel(api, userId, out _);
        await viewModel.RefreshCommand.ExecuteAsync();
        viewModel.SelectedActiveRoom = viewModel.ActiveRooms[0];
        viewModel.MessageText = "text";

        await viewModel.SendTextCommand.ExecuteAsync();

        Assert.Contains("Сеансовый ключ", viewModel.ErrorMessage);
        Assert.Empty(api.PublishedChunks);
    }

    [Fact]
    public async Task SendText_ManualRetryAfterTransientError_ReusesRequest()
    {
        Guid creatorId = Guid.NewGuid();
        Guid partnerId = Guid.NewGuid();
        RoomResponse? created = null;
        byte[]? partnerPublicKey = null;
        var api = new FakeMessengerApiClient
        {
            CurrentUserId = creatorId
        };
        api.Contacts.Add(new ContactResponse(partnerId, "partner"));
        api.CreateRoomHandler = (_, request) =>
        {
            created = new RoomResponse(
                Guid.NewGuid(),
                creatorId,
                partnerId,
                request.CreatorPublicKey.ToArray(),
                null,
                request.Algorithm,
                request.Mode,
                request.Padding,
                RoomStatus.Pending,
                CreatorConnected: true,
                PartnerConnected: false,
                DateTimeOffset.UtcNow,
                null,
                null,
                request.KeySizeBytes,
                request.Rounds);
            api.PendingRooms.Add(created);
            return Task.FromResult(created);
        };
        api.JoinRoomHandler = (_, _, request) =>
        {
            partnerPublicKey = request.PartnerPublicKey.ToArray();
            RoomResponse active = created! with
            {
                PartnerPublicKey = partnerPublicKey,
                Status = RoomStatus.Active,
                PartnerConnected = true,
                ActivatedAtUtc = DateTimeOffset.UtcNow
            };
            api.PendingRooms.Remove(created!);
            api.ActiveRooms.Add(active);
            return Task.FromResult(active);
        };
        var creatorStore = CreateSessionStore(creatorId, "creator");
        using var creatorCrypto = new RoomCryptoService(api);
        using var partnerCrypto = new RoomCryptoService(api);
        var viewModel = new RoomsViewModel(
            api,
            creatorStore,
            creatorCrypto);
        await viewModel.RefreshCommand.ExecuteAsync();
        viewModel.SelectedPartner = Assert.Single(
            viewModel.AcceptedContacts);
        await viewModel.CreateRoomCommand.ExecuteAsync();
        await partnerCrypto.JoinRoomAsync(
            "partner",
            api.PendingRooms.Single());
        api.PendingRooms.Clear();
        await viewModel.RefreshCommand.ExecuteAsync();
        viewModel.SelectedActiveRoom = Assert.Single(
            viewModel.ActiveRooms);
        int calls = 0;
        api.PublishHandler = (_, _, request, _) =>
        {
            calls++;
            api.PublishedChunks.Add(request);
            if (calls == 1)
            {
                throw new ApiException(
                    statusCode: null,
                    "Ответ сервера потерян.");
            }

            return Task.FromResult(new PublishEncryptedChunkResponse(
                request.MessageId,
                "queued"));
        };
        viewModel.MessageText = "Повторяемое сообщение";

        await viewModel.SendTextCommand.ExecuteAsync();
        Assert.NotEmpty(viewModel.ErrorMessage);
        Assert.Equal("Повторяемое сообщение", viewModel.MessageText);

        await viewModel.SendTextCommand.ExecuteAsync();

        Assert.Equal(2, api.PublishedChunks.Count);
        Assert.Same(
            api.PublishedChunks[0],
            api.PublishedChunks[1]);
        Assert.Equal(string.Empty, viewModel.MessageText);
    }

    private static RoomsViewModel CreateViewModel(
        FakeMessengerApiClient api,
        Guid currentUserId,
        out SessionStore sessionStore)
    {
        sessionStore = new SessionStore();
        sessionStore.Set(CreateSession(currentUserId, "current"));
        api.CurrentUserId = currentUserId;
        return new RoomsViewModel(api, sessionStore, new RoomCryptoService(api));
    }

    private static SessionStore CreateSessionStore(Guid userId, string login)
    {
        var store = new SessionStore();
        store.Set(CreateSession(userId, login));
        return store;
    }

    private static AuthResponse CreateSession(Guid userId, string login)
    {
        return new AuthResponse(
            $"token-{userId:D}",
            DateTimeOffset.UtcNow.AddHours(8),
            new AuthUserResponse(userId, login));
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
