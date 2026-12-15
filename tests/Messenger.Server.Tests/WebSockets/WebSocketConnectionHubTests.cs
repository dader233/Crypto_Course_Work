using System.Net.WebSockets;
using Messenger.Contracts.Delivery;
using Messenger.Server.WebSockets;

namespace Messenger.Server.Tests.WebSockets;

public sealed class WebSocketConnectionHubTests
{
    [Fact]
    public async Task DeliverAndWaitForAck_CompletesOnlyAfterMatchingAck()
    {
        Guid userId = Guid.NewGuid();
        var socket = new CapturingWebSocket();
        var connection = new WebSocketConnection(
            userId,
            Guid.NewGuid(),
            socket,
            DateTimeOffset.UtcNow.AddMinutes(5));
        var hub = new WebSocketConnectionHub();
        hub.AddConnection(connection);
        EncryptedEnvelope envelope = CreateEnvelope(userId);
        hub.SetReadyRooms(connection, [envelope.RoomId]);

        Task<DeliveryResult> delivery = hub.DeliverAndWaitForAckAsync(
            userId,
            envelope,
            CancellationToken.None);
        await socket.WaitForSendsAsync(1, TimeSpan.FromSeconds(2));

        Assert.False(delivery.IsCompleted);
        Assert.False(connection.TryAcknowledge(
            new DeliveryAck(envelope.RoomId, Guid.NewGuid(), envelope.FragmentIndex)));
        Assert.False(delivery.IsCompleted);
        Assert.True(connection.TryAcknowledge(
            new DeliveryAck(
                envelope.RoomId,
                envelope.MessageId,
                envelope.FragmentIndex)));

        DeliveryResult acknowledged = await delivery.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(envelope.MessageId, acknowledged.MessageId);
        Assert.Single(socket.SentFrames);
        Assert.Contains(
            DeliveryFrameTypes.Delivery,
            System.Text.Encoding.UTF8.GetString(socket.SentFrames[0]));
    }

    [Fact]
    public async Task DeliverAndWaitForAck_ResendsAfterConnectionLoss()
    {
        Guid userId = Guid.NewGuid();
        var firstSocket = new CapturingWebSocket();
        var secondSocket = new CapturingWebSocket();
        var first = new WebSocketConnection(
            userId,
            Guid.NewGuid(),
            firstSocket,
            DateTimeOffset.UtcNow.AddMinutes(5));
        var second = new WebSocketConnection(
            userId,
            Guid.NewGuid(),
            secondSocket,
            DateTimeOffset.UtcNow.AddMinutes(5));
        var hub = new WebSocketConnectionHub();
        hub.AddConnection(first);
        EncryptedEnvelope envelope = CreateEnvelope(userId);
        hub.SetReadyRooms(first, [envelope.RoomId]);

        Task<DeliveryResult> delivery = hub.DeliverAndWaitForAckAsync(
            userId,
            envelope,
            CancellationToken.None);
        await firstSocket.WaitForSendsAsync(1, TimeSpan.FromSeconds(2));
        hub.RemoveConnection(first);
        hub.AddConnection(second);
        hub.SetReadyRooms(second, [envelope.RoomId]);
        await secondSocket.WaitForSendsAsync(1, TimeSpan.FromSeconds(2));

        Assert.True(second.TryAcknowledge(
            new DeliveryAck(
                envelope.RoomId,
                envelope.MessageId,
                envelope.FragmentIndex)));
        DeliveryResult acknowledged = await delivery.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(envelope.MessageId, acknowledged.MessageId);
        Assert.Single(firstSocket.SentFrames);
        Assert.Single(secondSocket.SentFrames);
    }

    [Fact]
    public async Task DeliverAndWaitForAck_CancelsWhenDeliveryIsCanceled()
    {
        Guid userId = Guid.NewGuid();
        var socket = new CapturingWebSocket();
        var connection = new WebSocketConnection(
            userId,
            Guid.NewGuid(),
            socket,
            DateTimeOffset.UtcNow.AddMinutes(5));
        var hub = new WebSocketConnectionHub();
        hub.AddConnection(connection);
        using var cancellation = new CancellationTokenSource();
        EncryptedEnvelope envelope = CreateEnvelope(userId);
        hub.SetReadyRooms(connection, [envelope.RoomId]);

        Task<DeliveryResult> delivery = hub.DeliverAndWaitForAckAsync(
            userId,
            envelope,
            cancellation.Token);
        await socket.WaitForSendsAsync(1, TimeSpan.FromSeconds(2));
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => delivery);
        Assert.True(connection.IsOpen);
    }

    [Fact]
    public void CloseSession_AbortsOnlyConnectionsOfRevokedSession()
    {
        Guid userId = Guid.NewGuid();
        Guid revokedSession = Guid.NewGuid();
        var revokedSocket = new CapturingWebSocket();
        var activeSocket = new CapturingWebSocket();
        var revoked = new WebSocketConnection(
            userId,
            revokedSession,
            revokedSocket,
            DateTimeOffset.UtcNow.AddMinutes(5));
        var active = new WebSocketConnection(
            userId,
            Guid.NewGuid(),
            activeSocket,
            DateTimeOffset.UtcNow.AddMinutes(5));
        var hub = new WebSocketConnectionHub();
        hub.AddConnection(revoked);
        hub.AddConnection(active);

        int closed = hub.CloseSession(revokedSession);

        Assert.Equal(1, closed);
        Assert.False(revoked.IsOpen);
        Assert.True(active.IsOpen);
        Assert.Equal(WebSocketState.Aborted, revokedSocket.State);
        Assert.Equal(WebSocketState.Open, activeSocket.State);
    }

    [Fact]
    public async Task CancelRoom_ReleasesConnectionForMessagesFromOtherRoom()
    {
        Guid userId = Guid.NewGuid();
        var socket = new CapturingWebSocket();
        var connection = new WebSocketConnection(
            userId,
            Guid.NewGuid(),
            socket,
            DateTimeOffset.UtcNow.AddMinutes(5));
        var hub = new WebSocketConnectionHub();
        hub.AddConnection(connection);
        EncryptedEnvelope closedRoomEnvelope = CreateEnvelope(userId);
        EncryptedEnvelope otherRoomEnvelope = CreateEnvelope(userId);
        hub.SetReadyRooms(
            connection,
            [closedRoomEnvelope.RoomId, otherRoomEnvelope.RoomId]);

        Task<DeliveryResult> closedRoomDelivery = hub.DeliverAndWaitForAckAsync(
            userId,
            closedRoomEnvelope,
            CancellationToken.None);
        await socket.WaitForSendsAsync(1, TimeSpan.FromSeconds(2));

        Assert.Equal(1, hub.CancelRoom(closedRoomEnvelope.RoomId));
        await Assert.ThrowsAsync<RoomClosedDeliveryException>(
            () => closedRoomDelivery);

        Task<DeliveryResult> otherRoomDelivery = hub.DeliverAndWaitForAckAsync(
            userId,
            otherRoomEnvelope,
            CancellationToken.None);
        await socket.WaitForSendsAsync(2, TimeSpan.FromSeconds(2));
        Assert.True(connection.TryAcknowledge(new DeliveryAck(
            otherRoomEnvelope.RoomId,
            otherRoomEnvelope.MessageId,
            otherRoomEnvelope.FragmentIndex)));

        DeliveryResult acknowledged = await otherRoomDelivery.WaitAsync(
            TimeSpan.FromSeconds(2));
        Assert.Equal(otherRoomEnvelope.MessageId, acknowledged.MessageId);
    }

    [Fact]
    public async Task DeliverAndWaitForAck_DoesNotUseExpiredSession()
    {
        Guid userId = Guid.NewGuid();
        var socket = new CapturingWebSocket();
        var connection = new WebSocketConnection(
            userId,
            Guid.NewGuid(),
            socket,
            DateTimeOffset.UtcNow.AddSeconds(-1));
        var hub = new WebSocketConnectionHub();
        hub.AddConnection(connection);
        using var cancellation = new CancellationTokenSource(
            TimeSpan.FromMilliseconds(200));
        EncryptedEnvelope envelope = CreateEnvelope(userId);
        hub.SetReadyRooms(connection, [envelope.RoomId]);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => hub.DeliverAndWaitForAckAsync(
                userId,
                envelope,
                cancellation.Token));
        Assert.Empty(socket.SentFrames);
    }

    [Fact]
    public async Task CancellationAfterDisconnect_DoesNotLeaveEmptyGroup()
    {
        Guid userId = Guid.NewGuid();
        var socket = new CapturingWebSocket();
        var connection = new WebSocketConnection(
            userId,
            Guid.NewGuid(),
            socket,
            DateTimeOffset.UtcNow.AddMinutes(5));
        var hub = new WebSocketConnectionHub();
        hub.AddConnection(connection);
        using var cancellation = new CancellationTokenSource();
        EncryptedEnvelope envelope = CreateEnvelope(userId);
        hub.SetReadyRooms(connection, [envelope.RoomId]);

        Task<DeliveryResult> delivery = hub.DeliverAndWaitForAckAsync(
            userId,
            envelope,
            cancellation.Token);
        await socket.WaitForSendsAsync(1, TimeSpan.FromSeconds(2));
        hub.RemoveConnection(connection);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => delivery);
        Assert.Equal(0, hub.ActiveGroupCount);
    }

    [Fact]
    public async Task Delivery_WaitsUntilClientMarksRoomReady()
    {
        Guid userId = Guid.NewGuid();
        var socket = new CapturingWebSocket();
        var connection = new WebSocketConnection(
            userId,
            Guid.NewGuid(),
            socket,
            DateTimeOffset.UtcNow.AddMinutes(5));
        var hub = new WebSocketConnectionHub();
        hub.AddConnection(connection);
        EncryptedEnvelope envelope = CreateEnvelope(userId);

        Task<DeliveryResult> delivery = hub.DeliverAndWaitForAckAsync(
            userId,
            envelope,
            CancellationToken.None);

        Assert.False(connection.IsReadyForRoom(envelope.RoomId));
        Assert.Empty(socket.SentFrames);
        hub.SetReadyRooms(connection, [envelope.RoomId]);
        await socket.WaitForSendsAsync(1, TimeSpan.FromSeconds(2));
        Assert.True(connection.TryAcknowledge(new DeliveryAck(
            envelope.RoomId,
            envelope.MessageId,
            envelope.FragmentIndex)));
        Assert.True((await delivery.WaitAsync(TimeSpan.FromSeconds(2))).Accepted);
    }

    [Fact]
    public async Task RejectedPoisonMessage_DoesNotBlockNextMessage()
    {
        Guid userId = Guid.NewGuid();
        var socket = new CapturingWebSocket();
        var connection = new WebSocketConnection(
            userId,
            Guid.NewGuid(),
            socket,
            DateTimeOffset.UtcNow.AddMinutes(5));
        var hub = new WebSocketConnectionHub();
        hub.AddConnection(connection);
        EncryptedEnvelope poison = CreateEnvelope(userId);
        EncryptedEnvelope next = poison with
        {
            MessageId = Guid.NewGuid()
        };
        hub.SetReadyRooms(connection, [poison.RoomId]);

        Task<DeliveryResult> first = hub.DeliverAndWaitForAckAsync(
            userId,
            poison,
            CancellationToken.None);
        await socket.WaitForSendsAsync(1, TimeSpan.FromSeconds(2));
        Assert.True(connection.TryReject(new DeliveryReject(
            poison.RoomId,
            poison.MessageId,
            poison.FragmentIndex)));
        DeliveryResult firstResult =
            await first.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(firstResult.Accepted);

        Task<DeliveryResult> second = hub.DeliverAndWaitForAckAsync(
            userId,
            next,
            CancellationToken.None);
        await socket.WaitForSendsAsync(2, TimeSpan.FromSeconds(2));
        Assert.True(connection.TryAcknowledge(new DeliveryAck(
            next.RoomId,
            next.MessageId,
            next.FragmentIndex)));
        Assert.True((await second.WaitAsync(TimeSpan.FromSeconds(2))).Accepted);
    }

    [Fact]
    public async Task RemovingReadyRoom_ReleasesPendingDeliveryUntilReadyAgain()
    {
        Guid userId = Guid.NewGuid();
        var socket = new CapturingWebSocket();
        var connection = new WebSocketConnection(
            userId,
            Guid.NewGuid(),
            socket,
            DateTimeOffset.UtcNow.AddMinutes(5));
        var hub = new WebSocketConnectionHub();
        hub.AddConnection(connection);
        EncryptedEnvelope envelope = CreateEnvelope(userId);
        hub.SetReadyRooms(connection, [envelope.RoomId]);

        Task<DeliveryResult> delivery = hub.DeliverAndWaitForAckAsync(
            userId,
            envelope,
            CancellationToken.None);
        await socket.WaitForSendsAsync(1, TimeSpan.FromSeconds(2));
        hub.SetReadyRooms(connection, []);
        hub.SetReadyRooms(connection, [envelope.RoomId]);
        await socket.WaitForSendsAsync(2, TimeSpan.FromSeconds(2));
        Assert.True(connection.TryAcknowledge(new DeliveryAck(
            envelope.RoomId,
            envelope.MessageId,
            envelope.FragmentIndex)));
        Assert.Equal(
            envelope.MessageId,
            (await delivery.WaitAsync(TimeSpan.FromSeconds(2))).MessageId);
    }

    private static EncryptedEnvelope CreateEnvelope(Guid recipientId)
    {
        return new EncryptedEnvelope(
            "1",
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            recipientId,
            EncryptedPayloadKind.Text,
            null,
            0,
            1,
            Enumerable.Repeat((byte)0x11, 8).ToArray(),
            null,
            Enumerable.Repeat((byte)0x22, 16).ToArray());
    }

    private sealed class CapturingWebSocket : WebSocket
    {
        private readonly object _sync = new();
        private readonly List<TaskCompletionSource> _sendWaiters = [];
        private WebSocketState _state = WebSocketState.Open;

        public List<byte[]> SentFrames { get; } = [];

        public override WebSocketCloseStatus? CloseStatus => null;

        public override string? CloseStatusDescription => null;

        public override WebSocketState State => _state;

        public override string? SubProtocol => null;

        public override void Abort()
        {
            _state = WebSocketState.Aborted;
        }

        public override Task CloseAsync(
            WebSocketCloseStatus closeStatus,
            string? statusDescription,
            CancellationToken cancellationToken)
        {
            _state = WebSocketState.Closed;
            return Task.CompletedTask;
        }

        public override Task CloseOutputAsync(
            WebSocketCloseStatus closeStatus,
            string? statusDescription,
            CancellationToken cancellationToken)
        {
            _state = WebSocketState.Closed;
            return Task.CompletedTask;
        }

        public override void Dispose()
        {
            _state = WebSocketState.Closed;
        }

        public override Task<WebSocketReceiveResult> ReceiveAsync(
            ArraySegment<byte> buffer,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(new WebSocketReceiveResult(
                0,
                WebSocketMessageType.Close,
                endOfMessage: true));
        }

        public override Task SendAsync(
            ArraySegment<byte> buffer,
            WebSocketMessageType messageType,
            bool endOfMessage,
            CancellationToken cancellationToken)
        {
            lock (_sync)
            {
                SentFrames.Add(buffer.ToArray());
                foreach (TaskCompletionSource waiter in _sendWaiters)
                {
                    waiter.TrySetResult();
                }
            }

            return Task.CompletedTask;
        }

        public async Task WaitForSendsAsync(int count, TimeSpan timeout)
        {
            using var cancellation = new CancellationTokenSource(timeout);
            while (true)
            {
                Task waitTask;
                lock (_sync)
                {
                    if (SentFrames.Count >= count)
                    {
                        return;
                    }

                    var waiter = new TaskCompletionSource(
                        TaskCreationOptions.RunContinuationsAsynchronously);
                    _sendWaiters.Add(waiter);
                    waitTask = waiter.Task;
                }

                await waitTask.WaitAsync(cancellation.Token);
            }
        }
    }
}
