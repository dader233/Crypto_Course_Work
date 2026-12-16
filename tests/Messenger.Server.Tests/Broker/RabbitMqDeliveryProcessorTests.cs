using System.Net.WebSockets;
using System.Text.Json;
using Messenger.Contracts.Delivery;
using Messenger.Server.Broker;
using Messenger.Server.WebSockets;
using Microsoft.Extensions.Logging.Abstractions;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Messenger.Server.Tests.Broker;

public sealed class RabbitMqDeliveryProcessorTests
{
    [Fact]
    public async Task CanceledChannelGeneration_CannotAcknowledgeNewGeneration()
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
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(
            envelope,
            DeliveryJson.Options);
        var firstChannel = new RecordingDeliveryChannel();
        var secondChannel = new RecordingDeliveryChannel();
        var processor = new RabbitMqDeliveryProcessor(
            userId,
            hub,
            NullLogger.Instance);
        using var firstGeneration = new CancellationTokenSource();
        using var secondGeneration = new CancellationTokenSource();

        Task first = processor.HandleAsync(
            CreateArguments(body, deliveryTag: 7),
            firstChannel,
            firstGeneration.Token);
        await socket.WaitForSendsAsync(1, TimeSpan.FromSeconds(2));
        firstGeneration.Cancel();
        await first.WaitAsync(TimeSpan.FromSeconds(2));

        Task second = processor.HandleAsync(
            CreateArguments(body, deliveryTag: 11),
            secondChannel,
            secondGeneration.Token);
        await socket.WaitForSendsAsync(2, TimeSpan.FromSeconds(2));
        Assert.True(connection.TryAcknowledge(new DeliveryAck(
            envelope.RoomId,
            envelope.MessageId,
            envelope.FragmentIndex)));
        await second.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Empty(firstChannel.AcknowledgedTags);
        Assert.Empty(firstChannel.RejectedTags);
        Assert.Equal([11UL], secondChannel.AcknowledgedTags);
        Assert.Empty(secondChannel.RejectedTags);
    }

    [Fact]
    public async Task InvalidEnvelope_IsRejectedOnSourceChannel()
    {
        Guid userId = Guid.NewGuid();
        var hub = new WebSocketConnectionHub();
        var processor = new RabbitMqDeliveryProcessor(
            userId,
            hub,
            NullLogger.Instance);
        var channel = new RecordingDeliveryChannel();

        await processor.HandleAsync(
            CreateArguments(new byte[] { 1, 2, 3 }, deliveryTag: 42),
            channel,
            CancellationToken.None);

        Assert.Empty(channel.AcknowledgedTags);
        Assert.Equal([42UL], channel.RejectedTags);
    }

    private static BasicDeliverEventArgs CreateArguments(
        ReadOnlyMemory<byte> body,
        ulong deliveryTag)
    {
        return new BasicDeliverEventArgs(
            "consumer-tag",
            deliveryTag,
            redelivered: false,
            exchange: string.Empty,
            routingKey: "delivery",
            new BasicProperties(),
            body,
            CancellationToken.None);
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

    private sealed class RecordingDeliveryChannel : IRabbitMqDeliveryChannel
    {
        public List<ulong> AcknowledgedTags { get; } = [];

        public List<ulong> RejectedTags { get; } = [];

        public Task AcknowledgeAsync(
            ulong deliveryTag,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AcknowledgedTags.Add(deliveryTag);
            return Task.CompletedTask;
        }

        public Task RejectAsync(
            ulong deliveryTag,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RejectedTags.Add(deliveryTag);
            return Task.CompletedTask;
        }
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
