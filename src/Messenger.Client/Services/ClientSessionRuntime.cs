using System.Net.Http;
using Messenger.Client.LocalStorage;
using Messenger.Contracts.Rooms;

namespace Messenger.Client.Services;

public sealed class ClientSessionRuntime(
    RoomCryptoService crypto,
    IMessengerApiClient? api = null) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _sync = new();
    private LocalHistoryStore? _history;
    private ClientDeliveryService? _delivery;
    private CancellationTokenSource? _startCancellation;
    private string? _activeToken;
    private bool _disposed;

    public event Action<LocalMessageRecord>? MessageStored;

    public event Action<IncomingFileProgress>? FileProgress;

    public event Action<string>? StatusChanged;

    public async Task StartAsync(
        Guid userId,
        string token,
        CancellationToken cancellationToken = default)
    {
        CancellationTokenSource startCancellation;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _startCancellation?.Cancel();
            startCancellation =
                CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken);
            _startCancellation = startCancellation;
        }

        bool entered = false;
        try
        {
            await _gate
                .WaitAsync(startCancellation.Token)
                .ConfigureAwait(false);
            entered = true;
            await StopCoreAsync().ConfigureAwait(false);
            startCancellation.Token.ThrowIfCancellationRequested();

            var history = new LocalHistoryStore(
                LocalHistoryStore.GetDefaultDatabasePath(userId));
            await history
                .InitializeAsync(startCancellation.Token)
                .ConfigureAwait(false);
            _history = history;
            _activeToken = token;

            Guid[] readyRoomIds = await SynchronizeReadyRoomsAsync(
                    token,
                    startCancellation.Token)
                .ConfigureAwait(false);
            var delivery = new ClientDeliveryService(
                token,
                userId,
                history,
                crypto,
                api);
            delivery.MessageStored += record => MessageStored?.Invoke(record);
            delivery.FileProgress += progress => FileProgress?.Invoke(progress);
            delivery.Failed += message => StatusChanged?.Invoke(message);
            lock (_sync)
            {
                if (!_disposed)
                {
                    _delivery = delivery;
                }
            }

            try
            {
                await delivery
                    .StartAsync(
                        readyRoomIds,
                        startCancellation.Token)
                    .ConfigureAwait(false);
                StatusChanged?.Invoke("Фоновое получение сообщений активно.");
            }
            catch (Exception exception) when (
                exception is System.Net.WebSockets.WebSocketException
                    or OperationCanceledException
                    or InvalidOperationException
                    or HttpRequestException)
            {
                await delivery
                    .DisposeAsync()
                    .ConfigureAwait(false);
                lock (_sync)
                {
                    if (ReferenceEquals(_delivery, delivery))
                    {
                        _delivery = null;
                    }
                }

                if (!startCancellation.IsCancellationRequested)
                {
                    StatusChanged?.Invoke(
                        "Фоновое получение недоступно. История сохранена локально.");
                }
            }
        }
        finally
        {
            if (entered)
            {
                _gate.Release();
            }

            lock (_sync)
            {
                if (ReferenceEquals(_startCancellation, startCancellation))
                {
                    _startCancellation = null;
                }
            }

            startCancellation.Dispose();
        }
    }

    public async Task UpdateReadyRoomsAsync(
        CancellationToken cancellationToken = default)
    {
        string? token;
        ClientDeliveryService? delivery;
        lock (_sync)
        {
            if (_disposed || _activeToken is null)
            {
                return;
            }

            token = _activeToken;
            delivery = _delivery;
        }

        if (token is null || delivery is null)
        {
            return;
        }

        Guid[] readyRoomIds = await SynchronizeReadyRoomsAsync(
                token,
                cancellationToken)
            .ConfigureAwait(false);
        await delivery
            .UpdateReadyRoomsAsync(readyRoomIds, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task StopAsync()
    {
        lock (_sync)
        {
            _startCancellation?.Cancel();
        }

        if (_disposed)
        {
            return;
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void BeginShutdown()
    {
        lock (_sync)
        {
            _startCancellation?.Cancel();
        }

        ClientDeliveryService? delivery;
        lock (_sync)
        {
            delivery = _delivery;
        }

        delivery?.RequestStop();
    }

    public async Task<IReadOnlyList<LocalMessageRecord>> GetRoomMessagesAsync(
        Guid roomId,
        CancellationToken cancellationToken = default)
    {
        LocalHistoryStore? history = _history;
        return history is null
            ? []
            : await history
                .GetRoomMessagesAsync(roomId, cancellationToken)
                .ConfigureAwait(false);
    }

    public async Task StoreOutgoingTextAsync(
        Guid messageId,
        Guid roomId,
        Guid senderId,
        string text,
        CancellationToken cancellationToken = default)
    {
        LocalHistoryStore? history = _history;
        if (history is null)
        {
            return;
        }

        LocalMessageRecord record = await history.StoreOutgoingTextAsync(
                messageId,
                roomId,
                senderId,
                text,
                cancellationToken)
            .ConfigureAwait(false);
        MessageStored?.Invoke(record);
    }

    public async Task StoreOutgoingFileAsync(
        Guid transferId,
        Guid roomId,
        Guid senderId,
        FileTransferResult transfer,
        string localPath,
        CancellationToken cancellationToken = default)
    {
        LocalHistoryStore? history = _history;
        if (history is null)
        {
            return;
        }

        LocalMessageRecord record = await history.StoreOutgoingFileAsync(
                transferId,
                roomId,
                senderId,
                transfer,
                localPath,
                cancellationToken)
            .ConfigureAwait(false);
        MessageStored?.Invoke(record);
    }

    public async ValueTask DisposeAsync()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _startCancellation?.Cancel();
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
            _gate.Dispose();
        }
    }

    private async Task StopCoreAsync()
    {
        ClientDeliveryService? delivery;
        LocalHistoryStore? history;
        lock (_sync)
        {
            delivery = _delivery;
            history = _history;
            _delivery = null;
            _history = null;
            _activeToken = null;
        }

        if (delivery is not null)
        {
            await delivery
                .DisposeAsync()
                .ConfigureAwait(false);
        }

        if (history is not null)
        {
            await history
                .DisposeAsync()
                .ConfigureAwait(false);
        }

        StatusChanged?.Invoke("Фоновое получение остановлено.");
    }

    private async Task<Guid[]> SynchronizeReadyRoomsAsync(
        string token,
        CancellationToken cancellationToken)
    {
        if (api is null)
        {
            return [];
        }

        IReadOnlyList<RoomResponse> rooms = await api
            .GetActiveRoomsAsync(token, cancellationToken)
            .ConfigureAwait(false);
        var ready = new List<Guid>();
        foreach (RoomResponse room in rooms)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (crypto.TrySyncActiveRoom(room))
                {
                    ready.Add(room.RoomId);
                }
            }
            catch (RoomKeyException)
            {
            }
        }

        return ready.ToArray();
    }
}
