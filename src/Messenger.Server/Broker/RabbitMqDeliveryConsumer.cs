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
    private readonly Dictionary<Guid, Guid> _connectionUsers = [];
    private readonly Dictionary<Guid, HashSet<Guid>> _readyRoomsByConnection = [];
    private readonly Dictionary<Guid, UserSubscription> _subscriptions = [];
    private bool _disposed;

    public Task ConnectionOpenedAsync(Guid userId, Guid connectionId)
    {
        UserSubscription toStart;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_connectionUsers.TryAdd(connectionId, userId))
            {
                return Task.CompletedTask;
            }

            _connectionCounts.TryGetValue(userId, out int count);
            _connectionCounts[userId] = count + 1;
            _readyRoomsByConnection[connectionId] = [];

            if (_subscriptions.TryGetValue(userId, out UserSubscription? existing)
                && !existing.IsCompleted)
            {
                return Task.CompletedTask;
            }

            existing?.RequestStop();
            UserSubscription? created = null;
            created = new UserSubscription(
                userId,
                cancellationToken => _factory.CreateConnectionAsync(
                    clientProvidedName: "messenger-delivery-consumer",
                    cancellationToken: cancellationToken),
                _options,
                connectionHub,
                scopeFactory,
                verifyRoom: null,
                logger,
                subscription => OnSubscriptionStopped(userId, subscription));
            _subscriptions[userId] = created;
            toStart = created;
        }

        toStart.Start();
        return Task.CompletedTask;
    }

    public async Task UpdateReadyRoomsAsync(
        WebSocketConnection connection,
        IReadOnlyCollection<Guid> requestedRoomIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(requestedRoomIds);
        Guid[] requested = requestedRoomIds
            .Where(roomId => roomId != Guid.Empty)
            .Distinct()
            .ToArray();
        Guid[] valid;
        if (requested.Length == 0)
        {
            valid = [];
        }
        else
        {
            await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
            MessengerDbContext database =
                scope.ServiceProvider.GetRequiredService<MessengerDbContext>();
            valid = await database.Rooms
                .AsNoTracking()
                .Where(room =>
                    room.Status == RoomStatus.Active
                    && requested.Contains(room.Id)
                    && (room.CreatorId == connection.UserId
                        || room.PartnerId == connection.UserId))
                .Select(room => room.Id)
                .ToArrayAsync(cancellationToken);
        }

        connectionHub.SetReadyRooms(connection, valid);
        UserSubscription? subscription;
        Guid[] union;
        lock (_sync)
        {
            if (!_readyRoomsByConnection.TryGetValue(
                    connection.Id,
                    out HashSet<Guid>? current))
            {
                return;
            }

            current.Clear();
            current.UnionWith(valid);
            subscription = _subscriptions.GetValueOrDefault(connection.UserId);
            union = GetReadyRoomUnion(connection.UserId);
        }

        if (subscription is null || subscription.IsCompleted)
        {
            return;
        }

        await subscription.SetRoomsAsync(union, cancellationToken);
    }

    public async Task ConnectionClosedAsync(Guid userId, Guid connectionId)
    {
        UserSubscription? toStop = null;
        UserSubscription? toUpdate = null;
        Guid[]? remainingRooms = null;
        lock (_sync)
        {
            if (!_connectionUsers.TryGetValue(connectionId, out Guid mappedUserId)
                || mappedUserId != userId)
            {
                return;
            }

            _connectionUsers.Remove(connectionId);
            _readyRoomsByConnection.Remove(connectionId);
            if (!_connectionCounts.TryGetValue(userId, out int count))
            {
                return;
            }

            if (count > 1)
            {
                _connectionCounts[userId] = count - 1;
                if (_subscriptions.TryGetValue(
                        userId,
                        out UserSubscription? existing)
                    && !existing.IsCompleted)
                {
                    toUpdate = existing;
                    remainingRooms = GetReadyRoomUnion(userId);
                }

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
        else if (toUpdate is not null && remainingRooms is not null)
        {
            try
            {
                await toUpdate
                    .SetRoomsAsync(remainingRooms, CancellationToken.None)
                    .WaitAsync(OperationTimeout);
            }
            catch (TimeoutException)
            {
                logger.LogWarning(
                    "Не удалось обновить подписки RabbitMQ после закрытия WebSocket пользователя {UserId}.",
                    userId);
            }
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

            bool ready = _connectionUsers
                .Where(pair => pair.Value == userId)
                .Any(pair =>
                    _readyRoomsByConnection.TryGetValue(
                        pair.Key,
                        out HashSet<Guid>? rooms)
                    && rooms.Contains(roomId));
            if (!ready)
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
            _connectionUsers.Clear();
            _readyRoomsByConnection.Clear();
        }

        foreach (UserSubscription subscription in subscriptions)
        {
            subscription.RequestStop();
        }

        await Task.WhenAll(subscriptions.Select(item => item.StopAsync()));
    }

    private Guid[] GetReadyRoomUnion(Guid userId)
    {
        var rooms = new HashSet<Guid>();
        foreach ((Guid connectionId, Guid mappedUserId) in _connectionUsers)
        {
            if (mappedUserId == userId
                && _readyRoomsByConnection.TryGetValue(
                    connectionId,
                    out HashSet<Guid>? ready))
            {
                rooms.UnionWith(ready);
            }
        }

        return rooms.ToArray();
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

    internal sealed class UserSubscription
    {
        private readonly Guid _userId;
        private readonly Func<CancellationToken, Task<IConnection>>
            _createConnection;
        private readonly RabbitMqOptions _options;
        private readonly IServiceScopeFactory? _scopeFactory;
        private readonly Func<Guid, CancellationToken, Task<bool>>?
            _verifyRoom;
        private readonly ILogger _logger;
        private readonly Action<UserSubscription> _onStopped;
        private readonly RabbitMqDeliveryProcessor _processor;
        private readonly CancellationTokenSource _cts = new();
        private readonly Channel<bool> _wakeup =
            Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.DropWrite
            });
        private readonly object _desiredRoomsSync = new();
        private readonly object _signalSync = new();
        private readonly SemaphoreSlim _channelGate = new(1, 1);
        private readonly HashSet<Guid> _rooms = [];
        private readonly Dictionary<Guid, string> _consumerTags = [];
        private HashSet<Guid> _desiredRooms = [];
        private IConnection? _connection;
        private IChannel? _channel;
        private CancellationTokenSource? _channelLifetime;
        private Task? _runTask;
        private Exception? _pendingBrokerFailure;
        private bool _roomsChanged;
        private int _stopped;

        public UserSubscription(
            Guid userId,
            Func<CancellationToken, Task<IConnection>> createConnection,
            RabbitMqOptions options,
            WebSocketConnectionHub connectionHub,
            IServiceScopeFactory? scopeFactory,
            Func<Guid, CancellationToken, Task<bool>>? verifyRoom,
            ILogger logger,
            Action<UserSubscription> onStopped)
        {
            _userId = userId;
            _createConnection = createConnection;
            _options = options;
            _scopeFactory = scopeFactory;
            _verifyRoom = verifyRoom;
            _logger = logger;
            _onStopped = onStopped;
            _processor = new RabbitMqDeliveryProcessor(
                userId,
                connectionHub,
                logger);
        }

        public bool IsCompleted => _runTask?.IsCompleted ?? false;

        public void Start()
        {
            _runTask = RunAsync();
        }

        public Task SetRoomsAsync(
            IReadOnlyCollection<Guid> roomIds,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(roomIds);
            cancellationToken.ThrowIfCancellationRequested();
            var desired = roomIds.ToHashSet();
            lock (_desiredRoomsSync)
            {
                _desiredRooms = desired;
            }

            if (!SignalRoomsChanged())
            {
                return Task.FromException(
                    new InvalidOperationException(
                        "Команды подписки RabbitMQ уже закрыты."));
            }

            return Task.CompletedTask;
        }

        public void EnsureRoom(Guid roomId)
        {
            lock (_desiredRoomsSync)
            {
                if (!_desiredRooms.Contains(roomId))
                {
                    return;
                }
            }

            SignalRoomsChanged();
        }

        public void RequestStop()
        {
            Interlocked.Exchange(ref _stopped, 1);
            try
            {
                _cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            finally
            {
                Interlocked.Exchange(ref _stopped, 1);
                _wakeup.Writer.TryComplete();
            }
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
                await RabbitMqRecovery.RunRecoveryLoopAsync(
                    EstablishConsumerAsync,
                    ProcessRoomCommandsAsync,
                    RabbitMqPublisher.IsBrokerFailure,
                    async (attempt, exception, retryDelay) =>
                    {
                        _logger.LogWarning(
                            exception,
                            "Consumer RabbitMQ пользователя {UserId} прерван. Попытка {Attempt}; повтор через {RetryDelay}.",
                            _userId,
                            attempt,
                            retryDelay);
                        await CloseAsync();
                    },
                    attempt => RabbitMqRecovery.CalculateDelay(
                        attempt,
                        _options),
                    cancellationToken);
            }
            catch (ChannelClosedException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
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
                _wakeup.Writer.TryComplete();
                await CloseAsync();
                _onStopped(this);
                _cts.Dispose();
            }
        }

        private async Task EstablishConsumerAsync(
            CancellationToken cancellationToken)
        {
            await OpenAsync(cancellationToken);
            lock (_signalSync)
            {
                _pendingBrokerFailure = null;
                _roomsChanged = false;
            }

            while (_wakeup.Reader.TryRead(out _))
            {
            }

            await ReconcileRoomsAsync(
                GetDesiredRoomsSnapshot(),
                cancellationToken);
        }

        private async Task ProcessRoomCommandsAsync(
            CancellationToken cancellationToken)
        {
            while (true)
            {
                await _wakeup.Reader.ReadAsync(cancellationToken);
                Exception? failure;
                bool roomsChanged;
                lock (_signalSync)
                {
                    failure = _pendingBrokerFailure;
                    _pendingBrokerFailure = null;
                    roomsChanged = _roomsChanged;
                    _roomsChanged = false;
                }

                if (failure is not null)
                {
                    throw failure;
                }

                if (roomsChanged)
                {
                    await ReconcileRoomsAsync(
                        GetDesiredRoomsSnapshot(),
                        cancellationToken);
                }
            }
        }

        private HashSet<Guid> GetDesiredRoomsSnapshot()
        {
            lock (_desiredRoomsSync)
            {
                return _desiredRooms.ToHashSet();
            }
        }

        private void SignalBrokerFailure(Exception exception)
        {
            bool signal = false;
            lock (_signalSync)
            {
                if (_pendingBrokerFailure is null)
                {
                    _pendingBrokerFailure = exception;
                    signal = true;
                }
            }

            if (signal)
            {
                _wakeup.Writer.TryWrite(true);
            }
        }

        private bool SignalRoomsChanged()
        {
            lock (_signalSync)
            {
                _roomsChanged = true;
            }

            _wakeup.Writer.TryWrite(true);
            return Volatile.Read(ref _stopped) == 0;
        }

        private async Task OpenAsync(CancellationToken cancellationToken)
        {
            _connection = await _createConnection(cancellationToken);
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
                global: false,
                cancellationToken: cancellationToken);
            _connection.ConnectionRecoveryErrorAsync +=
                OnConnectionRecoveryErrorAsync;
            _channelLifetime =
                CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        }

        private Task OnConnectionRecoveryErrorAsync(
            object sender,
            ConnectionRecoveryErrorEventArgs args)
        {
            if (!_cts.IsCancellationRequested)
            {
                SignalBrokerFailure(new IOException(
                    "Автоматическое восстановление соединения RabbitMQ завершилось ошибкой."));
            }

            return Task.CompletedTask;
        }

        private async Task ReconcileRoomsAsync(
            IReadOnlyCollection<Guid> desired,
            CancellationToken cancellationToken)
        {
            Guid[] toRemove = _rooms
                .Where(roomId => !desired.Contains(roomId))
                .ToArray();
            foreach (Guid roomId in toRemove)
            {
                await UnsubscribeRoomAsync(roomId, cancellationToken);
            }

            foreach (Guid roomId in desired)
            {
                await SubscribeRoomAsync(roomId, cancellationToken);
            }
        }

        private async Task UnsubscribeRoomAsync(
            Guid roomId,
            CancellationToken cancellationToken)
        {
            if (!_consumerTags.Remove(roomId, out string? consumerTag))
            {
                _rooms.Remove(roomId);
                return;
            }

            try
            {
                await _channelGate.WaitAsync(cancellationToken);
                try
                {
                    if (_channel is not null)
                    {
                        await _channel.BasicCancelAsync(
                            consumerTag,
                            cancellationToken: cancellationToken);
                    }
                }
                finally
                {
                    _channelGate.Release();
                }
            }
            finally
            {
                _rooms.Remove(roomId);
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

            try
            {
                if (_verifyRoom is not null)
                {
                    if (!await _verifyRoom(roomId, cancellationToken))
                    {
                        _rooms.Remove(roomId);
                        return;
                    }

                    await SubscribeOnCurrentChannelAsync(
                        roomId,
                        cancellationToken);
                    return;
                }

                IServiceScopeFactory scopeFactory = _scopeFactory
                    ?? throw new InvalidOperationException(
                        "Не задан источник проверки комнаты RabbitMQ.");
                await using AsyncServiceScope scope =
                    scopeFactory.CreateAsyncScope();
                MessengerDbContext database =
                    scope.ServiceProvider.GetRequiredService<MessengerDbContext>();
                await using var transaction =
                    await database.Database.BeginTransactionAsync(
                        cancellationToken);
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

                await SubscribeOnCurrentChannelAsync(
                    roomId,
                    cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch
            {
                _rooms.Remove(roomId);
                _consumerTags.Remove(roomId);
                throw;
            }
        }

        private async Task SubscribeOnCurrentChannelAsync(
            Guid roomId,
            CancellationToken cancellationToken)
        {
            await _channelGate.WaitAsync(cancellationToken);
            try
            {
                IChannel channel = _channel
                    ?? throw new InvalidOperationException(
                        "Канал RabbitMQ ещё не открыт.");
                string queueName =
                    RabbitMqTopology.QueueName(roomId, _userId);
                await RabbitMqTopology.DeclareAsync(
                    channel,
                    _options,
                    queueName,
                    cancellationToken);
                CancellationToken generationToken =
                    _channelLifetime?.Token
                    ?? throw new InvalidOperationException(
                        "Время жизни канала RabbitMQ не создано.");
                var deliveryChannel = new RabbitMqDeliveryChannel(
                    channel,
                    _channelGate);
                var consumer = new AsyncEventingBasicConsumer(channel);
                consumer.ReceivedAsync += async (_, args) =>
                {
                    try
                    {
                        await _processor.HandleAsync(
                            args,
                            deliveryChannel,
                            generationToken);
                    }
                    catch (OperationCanceledException)
                        when (generationToken.IsCancellationRequested)
                    {
                    }
                    catch (Exception exception) when (
                        RabbitMqPublisher.IsBrokerFailure(exception))
                    {
                        _logger.LogWarning(
                            exception,
                            "Не удалось подтвердить обработку сообщения RabbitMQ пользователя {UserId}.",
                            _userId);
                        SignalBrokerFailure(exception);
                    }
                    catch (Exception exception)
                    {
                        _logger.LogError(
                            exception,
                            "Обработчик RabbitMQ пользователя {UserId} завершился с ошибкой.",
                            _userId);
                        SignalBrokerFailure(exception);
                    }
                };
                string consumerTag = await channel.BasicConsumeAsync(
                    queue: queueName,
                    autoAck: false,
                    consumer: consumer,
                    cancellationToken: cancellationToken);
                _consumerTags[roomId] = consumerTag;
            }
            finally
            {
                _channelGate.Release();
            }
        }

        private async Task CloseAsync()
        {
            CancellationTokenSource? channelLifetime =
                Interlocked.Exchange(ref _channelLifetime, null);
            channelLifetime?.Cancel();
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
                    _connection.ConnectionRecoveryErrorAsync -=
                        OnConnectionRecoveryErrorAsync;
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

                _rooms.Clear();
                _consumerTags.Clear();
            }
            finally
            {
                channelLifetime?.Dispose();
                _channelGate.Release();
            }
        }
    }
}
