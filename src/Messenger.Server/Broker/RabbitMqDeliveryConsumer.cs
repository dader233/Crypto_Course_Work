using System.Threading.Channels;
using Messenger.Contracts.Delivery;
using Messenger.Contracts.Rooms;
using Messenger.Server.Persistence;
using Messenger.Server.Rooms;
using Messenger.Server.WebSockets;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Messenger.Server.Broker;

public sealed class RabbitMqDeliveryConsumer(
    IOptions<RabbitMqOptions> options,
    WebSocketConnectionHub connectionHub,
    IServiceScopeFactory scopeFactory,
    ILogger<RabbitMqDeliveryConsumer> logger)
    : IAsyncDisposable
{
    private static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ConnectionTimeout = TimeSpan.FromSeconds(5);
    private readonly RabbitMqOptions _options = options.Value;
    private readonly ConnectionFactory _factory = new()
    {
        HostName = options.Value.HostName,
        Port = options.Value.Port,
        UserName = options.Value.UserName,
        Password = options.Value.Password,
        VirtualHost = options.Value.VirtualHost,
        ContinuationTimeout = OperationTimeout,
        HandshakeContinuationTimeout = OperationTimeout,
        RequestedConnectionTimeout = ConnectionTimeout,
        AutomaticRecoveryEnabled = true,
        TopologyRecoveryEnabled = true,
        ConsumerDispatchConcurrency = 1
    };
    private readonly object _sync = new();
    private readonly Dictionary<Guid, int> _connectionCounts = [];
    private readonly Dictionary<Guid, UserSubscription> _subscriptions = [];
    private bool _disposed;

    public Task ConnectionOpenedAsync(Guid userId)
    {
        UserSubscription toStart;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _connectionCounts.TryGetValue(userId, out int count);
            _connectionCounts[userId] = count + 1;

            if (_subscriptions.TryGetValue(userId, out UserSubscription? existing)
                && !existing.IsCompleted)
            {
                return Task.CompletedTask;
            }

            existing?.RequestStop();
            UserSubscription? created = null;
            created = new UserSubscription(
                userId,
                _factory,
                _options,
                connectionHub,
                scopeFactory,
                logger,
                subscription => OnSubscriptionStopped(userId, subscription));
            _subscriptions[userId] = created;
            toStart = created;
        }

        toStart.Start();
        return Task.CompletedTask;
    }

    public async Task ConnectionClosedAsync(Guid userId)
    {
        UserSubscription? toStop = null;
        lock (_sync)
        {
            if (!_connectionCounts.TryGetValue(userId, out int count))
            {
                return;
            }

            if (count > 1)
            {
                _connectionCounts[userId] = count - 1;
                return;
            }

            _connectionCounts.Remove(userId);
            if (_subscriptions.Remove(userId, out UserSubscription? subscription))
            {
                toStop = subscription;
            }
        }

        if (toStop is not null)
        {
            await toStop.StopAsync();
        }
    }

    public void EnsureRoom(Guid userId, Guid roomId)
    {
        UserSubscription? subscription;
        lock (_sync)
        {
            if (_disposed
                || !_subscriptions.TryGetValue(userId, out subscription)
                || subscription.IsCompleted)
            {
                return;
            }
        }

        subscription.EnsureRoom(roomId);
    }

    public async ValueTask DisposeAsync()
    {
        UserSubscription[] subscriptions;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            subscriptions = _subscriptions.Values.ToArray();
            _subscriptions.Clear();
            _connectionCounts.Clear();
        }

        foreach (UserSubscription subscription in subscriptions)
        {
            subscription.RequestStop();
        }

        await Task.WhenAll(subscriptions.Select(item => item.StopAsync()));
    }

    private void OnSubscriptionStopped(Guid userId, UserSubscription subscription)
    {
        lock (_sync)
        {
            if (_subscriptions.TryGetValue(userId, out UserSubscription? current)
                && ReferenceEquals(current, subscription))
            {
                _subscriptions.Remove(userId);
            }
        }
    }

    private sealed class UserSubscription
    {
        private readonly Guid _userId;
        private readonly ConnectionFactory _factory;
        private readonly RabbitMqOptions _options;
        private readonly WebSocketConnectionHub _connectionHub;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger _logger;
        private readonly Action<UserSubscription> _onStopped;
        private readonly CancellationTokenSource _cts = new();
        private readonly Channel<Guid> _roomCommands =
            Channel.CreateUnbounded<Guid>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false
            });
        private readonly SemaphoreSlim _channelGate = new(1, 1);
        private readonly HashSet<Guid> _rooms = [];
        private IConnection? _connection;
        private IChannel? _channel;
        private Task? _runTask;

        public UserSubscription(
            Guid userId,
            ConnectionFactory factory,
            RabbitMqOptions options,
            WebSocketConnectionHub connectionHub,
            IServiceScopeFactory scopeFactory,
            ILogger logger,
            Action<UserSubscription> onStopped)
        {
            _userId = userId;
            _factory = factory;
            _options = options;
            _connectionHub = connectionHub;
            _scopeFactory = scopeFactory;
            _logger = logger;
            _onStopped = onStopped;
        }

        public bool IsCompleted => _runTask?.IsCompleted ?? false;

        public void Start()
        {
            _runTask = RunAsync();
        }

        public void EnsureRoom(Guid roomId)
        {
            _roomCommands.Writer.TryWrite(roomId);
        }

        public void RequestStop()
        {
            _roomCommands.Writer.TryComplete();
            _cts.Cancel();
        }

        public async Task StopAsync()
        {
            RequestStop();
            Task? runTask = _runTask;
            if (runTask is null)
            {
                return;
            }

            try
            {
                await runTask.WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch (TimeoutException)
            {
                _logger.LogWarning(
                    "Consumer RabbitMQ пользователя {UserId} не завершился за отведённое время.",
                    _userId);
            }
            catch (OperationCanceledException)
            {
            }
        }

        private async Task RunAsync()
        {
            CancellationToken cancellationToken = _cts.Token;
            try
            {
                await OpenAsync(cancellationToken);
                await SubscribeActiveRoomsAsync(cancellationToken);

                while (true)
                {
                    Guid roomId = await _roomCommands.Reader.ReadAsync(cancellationToken);
                    await SubscribeRoomAsync(roomId, cancellationToken);
                }
            }
            catch (ChannelClosedException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception exception) when (RabbitMqPublisher.IsBrokerFailure(exception))
            {
                _logger.LogWarning(
                    exception,
                    "Consumer RabbitMQ пользователя {UserId} остановлен из-за отказа брокера.",
                    _userId);
            }
            catch (Exception exception)
            {
                _logger.LogError(
                    exception,
                    "Consumer RabbitMQ пользователя {UserId} завершился с ошибкой.",
                    _userId);
            }
            finally
            {
                _roomCommands.Writer.TryComplete();
                await CloseAsync();
                _onStopped(this);
            }
        }

        private async Task OpenAsync(CancellationToken cancellationToken)
        {
            _connection = await _factory.CreateConnectionAsync(
                clientProvidedName: "messenger-delivery-consumer",
                cancellationToken: cancellationToken);
            _channel = await _connection.CreateChannelAsync(
                new CreateChannelOptions(
                    publisherConfirmationsEnabled: false,
                    publisherConfirmationTrackingEnabled: false,
                    outstandingPublisherConfirmationsRateLimiter: null,
                    consumerDispatchConcurrency: 1),
                cancellationToken);
            await _channel.BasicQosAsync(
                prefetchSize: 0,
                prefetchCount: 1,
                global: true,
                cancellationToken: cancellationToken);
        }

        private async Task SubscribeActiveRoomsAsync(CancellationToken cancellationToken)
        {
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            MessengerDbContext database =
                scope.ServiceProvider.GetRequiredService<MessengerDbContext>();
            Guid[] roomIds = await database.Rooms
                .AsNoTracking()
                .Where(room =>
                    room.Status == RoomStatus.Active
                    && (room.CreatorId == _userId || room.PartnerId == _userId))
                .Select(room => room.Id)
                .ToArrayAsync(cancellationToken);

            foreach (Guid roomId in roomIds)
            {
                await SubscribeRoomAsync(roomId, cancellationToken);
            }
        }

        private async Task SubscribeRoomAsync(
            Guid roomId,
            CancellationToken cancellationToken)
        {
            if (!_rooms.Add(roomId))
            {
                return;
            }

            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            MessengerDbContext database =
                scope.ServiceProvider.GetRequiredService<MessengerDbContext>();
            await using var transaction =
                await database.Database.BeginTransactionAsync(cancellationToken);
            Room? room = await RoomRowLock.FindAsync(
                database,
                roomId,
                cancellationToken);
            if (room is null
                || room.Status != RoomStatus.Active
                || !room.IsParticipant(_userId))
            {
                _rooms.Remove(roomId);
                return;
            }

            try
            {
                await _channelGate.WaitAsync(cancellationToken);
                try
                {
                    IChannel channel = _channel
                        ?? throw new InvalidOperationException(
                            "Канал RabbitMQ ещё не открыт.");
                    string queueName = RabbitMqTopology.QueueName(roomId, _userId);
                    await RabbitMqTopology.DeclareAsync(
                        channel,
                        _options,
                        queueName,
                        cancellationToken);
                    var consumer = new AsyncEventingBasicConsumer(channel);
                    consumer.ReceivedAsync += (_, args) =>
                        HandleDeliveryAsync(args, cancellationToken);
                    await channel.BasicConsumeAsync(
                        queue: queueName,
                        autoAck: false,
                        consumer: consumer,
                        cancellationToken: cancellationToken);
                }
                finally
                {
                    _channelGate.Release();
                }

                await transaction.CommitAsync(cancellationToken);
            }
            catch
            {
                _rooms.Remove(roomId);
                throw;
            }
        }

        private async Task HandleDeliveryAsync(
            BasicDeliverEventArgs args,
            CancellationToken cancellationToken)
        {
            if (!DeliveryFrameCodec.TryReadEnvelope(
                    args.Body.Span,
                    out EncryptedEnvelope? envelope,
                    out _)
                || envelope is null
                || envelope.RecipientId != _userId)
            {
                _logger.LogWarning(
                    "Consumer RabbitMQ отклонил повреждённый или чужой конверт пользователя {UserId}.",
                    _userId);
                await RejectAsync(args.DeliveryTag, cancellationToken);
                return;
            }

            bool acknowledged;
            try
            {
                await _connectionHub.DeliverAndWaitForAckAsync(
                    _userId,
                    envelope,
                    cancellationToken);
                acknowledged = true;
            }
            catch (RoomClosedDeliveryException)
            {
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                _logger.LogError(
                    exception,
                    "Не удалось передать сообщение пользователю {UserId} через WebSocket.",
                    _userId);
                return;
            }

            if (acknowledged)
            {
                await AcknowledgeAsync(args.DeliveryTag, cancellationToken);
            }
        }

        private async Task RejectAsync(
            ulong deliveryTag,
            CancellationToken cancellationToken)
        {
            try
            {
                await _channelGate.WaitAsync(cancellationToken);
                try
                {
                    if (_channel is null)
                    {
                        return;
                    }

                    await _channel.BasicRejectAsync(
                        deliveryTag,
                        requeue: false,
                        cancellationToken: cancellationToken);
                }
                finally
                {
                    _channelGate.Release();
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception exception) when (RabbitMqPublisher.IsBrokerFailure(exception))
            {
                _logger.LogWarning(
                    exception,
                    "Не удалось отклонить повреждённое сообщение RabbitMQ пользователя {UserId}.",
                    _userId);
                _cts.Cancel();
            }
        }

        private async Task AcknowledgeAsync(
            ulong deliveryTag,
            CancellationToken cancellationToken)
        {
            try
            {
                await _channelGate.WaitAsync(cancellationToken);
                try
                {
                    if (_channel is null)
                    {
                        return;
                    }

                    await _channel.BasicAckAsync(
                        deliveryTag,
                        multiple: false,
                        cancellationToken: cancellationToken);
                }
                finally
                {
                    _channelGate.Release();
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception exception) when (RabbitMqPublisher.IsBrokerFailure(exception))
            {
                _logger.LogWarning(
                    exception,
                    "Не удалось подтвердить доставку RabbitMQ пользователя {UserId}.",
                    _userId);
                _cts.Cancel();
            }
        }

        private async Task CloseAsync()
        {
            await _channelGate.WaitAsync();
            try
            {
                if (_channel is not null)
                {
                    try
                    {
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                        await _channel.AbortAsync(timeout.Token);
                    }
                    catch (Exception exception)
                    {
                        _logger.LogDebug(
                            exception,
                            "Не удалось штатно прервать канал consumer RabbitMQ.");
                    }
                    finally
                    {
                        _channel.Dispose();
                        _channel = null;
                    }
                }

                if (_connection is not null)
                {
                    try
                    {
                        await _connection.AbortAsync(TimeSpan.FromSeconds(5));
                    }
                    catch (Exception exception)
                    {
                        _logger.LogDebug(
                            exception,
                            "Не удалось штатно прервать соединение consumer RabbitMQ.");
                    }
                    finally
                    {
                        _connection.Dispose();
                        _connection = null;
                    }
                }
            }
            finally
            {
                _channelGate.Release();
            }
        }
    }
}
