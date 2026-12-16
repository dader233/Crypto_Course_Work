using System.Data.Common;
using System.IO;
using System.Net.WebSockets;
using System.Security.Cryptography;
using Messenger.Client.LocalStorage;
using Messenger.Contracts.Delivery;
using Messenger.Contracts.Rooms;
using Microsoft.EntityFrameworkCore;

namespace Messenger.Client.Services;

public sealed record IncomingFileProgress(
    Guid RoomId,
    Guid TransferId,
    string FileName,
    int ReceivedChunks,
    int TotalChunks);

public sealed class ClientDeliveryService : IAsyncDisposable
{
    private const int ReceiveBufferSize = 16 * 1024;
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(5);

    private readonly string _token;
    private readonly Guid _userId;
    private readonly LocalHistoryStore _history;
    private readonly RoomCryptoService _crypto;
    private readonly IMessengerApiClient? _api;
    private readonly Func<string, IDeliveryTransport> _transportFactory;
    private readonly Func<TimeSpan, CancellationToken, Task> _reconnectDelay;
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private readonly object _sync = new();
    private IDeliveryTransport? _transport;
    private IDeliveryTransport? _connectingTransport;
    private CancellationTokenSource? _lifetime;
    private Task? _connectionTask;
    private HashSet<Guid> _readyRooms = [];
    private long _readyVersion;
    private bool _starting;
    private bool _disposed;

    public ClientDeliveryService(
        string token,
        Guid userId,
        LocalHistoryStore history,
        RoomCryptoService crypto,
        IMessengerApiClient? api = null)
        : this(
            token,
            userId,
            history,
            crypto,
            api,
            static accessToken => new ClientWebSocketTransport(
                accessToken,
                new Uri("ws://localhost:5080/api/ws")))
    {
    }

    internal ClientDeliveryService(
        string token,
        Guid userId,
        LocalHistoryStore history,
        RoomCryptoService crypto,
        IMessengerApiClient? api,
        Func<string, IDeliveryTransport> transportFactory,
        Func<TimeSpan, CancellationToken, Task>? reconnectDelay = null)
    {
        _token = token;
        _userId = userId;
        _history = history;
        _crypto = crypto;
        _api = api;
        _transportFactory = transportFactory;
        _reconnectDelay = reconnectDelay ?? Task.Delay;
    }

    public event Action<LocalMessageRecord>? MessageStored;

    public event Action<IncomingFileProgress>? FileProgress;

    public event Action<string>? Failed;

    public async Task StartAsync(
        IReadOnlyCollection<Guid> readyRoomIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(readyRoomIds);
        CancellationTokenSource lifetime;
        var firstOutcome = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_starting || _lifetime is not null)
            {
                return;
            }

            _starting = true;
            _readyRooms = readyRoomIds
                .Where(roomId => roomId != Guid.Empty)
                .ToHashSet();
            _readyVersion++;
            lifetime =
                CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken);
            _lifetime = lifetime;
            _connectionTask = Task.Run(
                () => RunConnectionLoopAsync(
                    lifetime,
                    firstOutcome));
        }

        try
        {
            await firstOutcome.Task.ConfigureAwait(false);
        }
        finally
        {
            lock (_sync)
            {
                if (ReferenceEquals(_lifetime, lifetime))
                {
                    _starting = false;
                }
            }
        }
    }

    public async Task UpdateReadyRoomsAsync(
        IReadOnlyCollection<Guid> roomIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(roomIds);
        IDeliveryTransport? transport;
        long version;
        Guid[] snapshot;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _readyRooms = roomIds
                .Where(roomId => roomId != Guid.Empty)
                .ToHashSet();
            snapshot = _readyRooms.ToArray();
            version = ++_readyVersion;
            transport = _transport;
        }

        if (transport is null || !transport.IsOpen)
        {
            return;
        }

        byte[] frame = SerializeReady(snapshot);
        await SendFrameAsync(
                transport,
                frame,
                version,
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task ProcessEnvelopeAsync(
        EncryptedEnvelope envelope,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (envelope.RecipientId != _userId)
        {
            throw new InvalidOperationException(
                "Входящий фрагмент адресован другому пользователю.");
        }

        if (!_crypto.TryGetParameters(
                envelope.RoomId,
                out RoomCryptoParameters parameters)
            && (!await TryPrepareRoomContextAsync(
                    envelope.RoomId,
                    cancellationToken)
                .ConfigureAwait(false)
                || !_crypto.TryGetParameters(
                    envelope.RoomId,
                    out parameters)))
        {
            throw new SessionKeyUnavailableException(
                "Для входящего фрагмента отсутствует сеансовый ключ комнаты.");
        }

        switch (envelope.Kind)
        {
            case EncryptedPayloadKind.Text:
                {
                    string text;
                    try
                    {
                        text = _crypto.DecryptText(
                            envelope.RoomId,
                            parameters.Algorithm,
                            parameters.Mode,
                            parameters.Padding,
                            envelope.InitializationVector,
                            envelope.Delta ?? [],
                            envelope.Ciphertext,
                            parameters.Rounds);
                    }
                    catch (Exception exception) when (
                        exception is CryptographicException
                            or ArgumentException
                            or InvalidDataException)
                    {
                        throw new InvalidDataException(
                            "Входящий текстовый фрагмент повреждён.",
                            exception);
                    }

                    IncomingChunkResult result =
                        await _history.StoreIncomingTextAsync(
                                envelope,
                                text,
                                cancellationToken)
                            .ConfigureAwait(false);
                    if (result.Message is not null)
                    {
                        MessageStored?.Invoke(result.Message);
                    }

                    break;
                }
            case EncryptedPayloadKind.FileChunk:
                {
                    FileChunkPayload payload;
                    try
                    {
                        payload = _crypto.DecryptFileChunk(
                            envelope.RoomId,
                            parameters.Algorithm,
                            parameters.Mode,
                            parameters.Padding,
                            parameters.Rounds,
                            envelope.InitializationVector,
                            envelope.Delta ?? [],
                            envelope.Ciphertext);
                    }
                    catch (Exception exception) when (
                        exception is CryptographicException
                            or ArgumentException
                            or InvalidDataException)
                    {
                        throw new InvalidDataException(
                            "Входящий файловый фрагмент повреждён.",
                            exception);
                    }

                    try
                    {
                        IncomingChunkResult result =
                            await _history.StoreIncomingFileChunkAsync(
                                    envelope,
                                    payload,
                                    cancellationToken)
                                .ConfigureAwait(false);
                        if (result.Message is not null)
                        {
                            MessageStored?.Invoke(result.Message);
                        }
                        else if (result.Status == IncomingChunkStatus.Progress)
                        {
                            FileProgress?.Invoke(new IncomingFileProgress(
                                envelope.RoomId,
                                payload.TransferId,
                                payload.FileName,
                                result.ReceivedChunks,
                                result.TotalChunks));
                        }
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(payload.Data);
                    }

                    break;
                }
            default:
                throw new InvalidDataException(
                    "Неизвестный тип входящего фрагмента.");
        }
    }

    public void RequestStop()
    {
        lock (_sync)
        {
            _lifetime?.Cancel();
            _transport?.Abort();
            _connectingTransport?.Abort();
        }
    }

    public async Task StopAsync()
    {
        if (_disposed)
        {
            return;
        }

        await StopCoreAsync().ConfigureAwait(false);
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
        }

        await StopCoreAsync().ConfigureAwait(false);
    }

    private async Task StopCoreAsync()
    {
        CancellationTokenSource? lifetime;
        IDeliveryTransport? transport;
        IDeliveryTransport? connectingTransport;
        Task? connectionTask;
        lock (_sync)
        {
            lifetime = _lifetime;
            transport = _transport;
            connectingTransport = _connectingTransport;
            connectionTask = _connectionTask;
            _lifetime = null;
            _transport = null;
            _connectingTransport = null;
            _connectionTask = null;
            _starting = false;
        }

        try
        {
            lifetime?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        transport?.Abort();
        connectingTransport?.Abort();
        if (connectionTask is not null)
        {
            try
            {
                await connectionTask
                    .WaitAsync(StopTimeout)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is OperationCanceledException
                    or TimeoutException
                    or WebSocketException)
            {
            }
        }

        transport?.Dispose();
        connectingTransport?.Dispose();
        lifetime?.Dispose();
    }

    private async Task<string?> ReceiveLoopAsync(
        IDeliveryTransport transport,
        CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[ReceiveBufferSize];
        while (transport.IsOpen)
        {
            using var frame = new MemoryStream();
            WebSocketReceiveResult result;
            do
            {
                result = await transport
                    .ReceiveAsync(
                        new ArraySegment<byte>(buffer),
                        cancellationToken)
                    .ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    return "WebSocket-соединение закрыто сервером.";
                }

                if (result.MessageType != WebSocketMessageType.Text
                    || frame.Length + result.Count
                        > DeliveryFrameCodec.MaximumDeliveryFrameBytes)
                {
                    throw new InvalidDataException(
                        "Получен некорректный WebSocket-кадр.");
                }

                frame.Write(buffer.AsSpan(0, result.Count));
            }
            while (!result.EndOfMessage);

            if (!DeliveryFrameCodec.TryReadDelivery(
                    frame.GetBuffer().AsSpan(
                        0,
                        checked((int)frame.Length)),
                    out EncryptedEnvelope? envelope,
                    out _)
                || envelope is null
                || envelope.RecipientId != _userId)
            {
                throw new InvalidDataException(
                    "Получен некорректный или чужой конверт.");
            }

            try
            {
                await ProcessEnvelopeAsync(envelope, cancellationToken)
                    .ConfigureAwait(false);
                await SendNoticeAsync(
                        transport,
                        ack: new DeliveryAck(
                            envelope.RoomId,
                            envelope.MessageId,
                            envelope.FragmentIndex),
                        cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (
                exception is CryptographicException
                    or ArgumentException
                    or InvalidDataException)
            {
                if (envelope.Kind == EncryptedPayloadKind.FileChunk
                    && envelope.TransferId is { } transferId)
                {
                    try
                    {
                        await _history
                            .DiscardIncompleteTransferAsync(
                                transferId,
                                cancellationToken)
                            .ConfigureAwait(false);
                    }
                    catch (Exception cleanupException) when (
                        cleanupException is DbException
                            or DbUpdateException
                            or IOException)
                    {
                        return "Не удалось очистить повреждённую передачу файла.";
                    }
                }

                await SendNoticeAsync(
                        transport,
                        rejection: new DeliveryReject(
                            envelope.RoomId,
                            envelope.MessageId,
                            envelope.FragmentIndex),
                        cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is SessionKeyUnavailableException
                    or InvalidOperationException
                    or IOException
                    or UnauthorizedAccessException
                    or System.Security.SecurityException
                    or ApiException
                    or DbException
                    or DbUpdateException)
            {
                return "Не удалось обработать входящий фрагмент. Он не подтверждён.";
            }
        }

        return "WebSocket-соединение потеряно.";
    }

    private async Task<bool> TryPrepareRoomContextAsync(
        Guid roomId,
        CancellationToken cancellationToken)
    {
        if (_api is null)
        {
            return false;
        }

        IReadOnlyList<RoomResponse> rooms = await _api
            .GetActiveRoomsAsync(_token, cancellationToken)
            .ConfigureAwait(false);
        RoomResponse? room = rooms.SingleOrDefault(item => item.RoomId == roomId);
        if (room is null)
        {
            return false;
        }

        try
        {
            return _crypto.TrySyncActiveRoom(room);
        }
        catch (RoomKeyException exception)
        {
            throw new InvalidDataException(
                "Параметры комнаты не прошли проверку DH.",
                exception);
        }
    }

    private Task SendNoticeAsync(
        IDeliveryTransport transport,
        DeliveryAck? ack = null,
        DeliveryReject? rejection = null,
        CancellationToken cancellationToken = default)
    {
        byte[] frame = ack is not null
            ? DeliveryFrameCodec.SerializeAck(ack)
            : rejection is not null
                ? DeliveryFrameCodec.SerializeReject(rejection)
                : throw new ArgumentException(
                    "Не задан служебный кадр доставки.");
        return SendFrameAsync(
            transport,
            frame,
            expectedVersion: null,
            cancellationToken);
    }

    private async Task SendFrameAsync(
        IDeliveryTransport transport,
        byte[] frame,
        long? expectedVersion,
        CancellationToken cancellationToken)
    {
        await _sendGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_sync)
            {
                if (!ReferenceEquals(_transport, transport))
                {
                    throw new WebSocketException(
                        "WebSocket-соединение уже заменено или закрыто.");
                }

                if (expectedVersion.HasValue
                    && expectedVersion.Value != _readyVersion)
                {
                    return;
                }
            }

            await transport
                .SendTextAsync(frame, cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            transport.Abort();
            throw;
        }
        finally
        {
            _sendGate.Release();
        }
    }

    private (byte[] Frame, long Version) CreateReadySnapshotCore()
    {
        Guid[] snapshot = _readyRooms.ToArray();
        long version = ++_readyVersion;
        return (SerializeReady(snapshot), version);
    }

    private static byte[] SerializeReady(IReadOnlyCollection<Guid> roomIds)
    {
        return DeliveryFrameCodec.SerializeReady(roomIds);
    }

    private async Task RunConnectionLoopAsync(
        CancellationTokenSource lifetime,
        TaskCompletionSource<bool> firstOutcome)
    {
        CancellationToken cancellationToken = lifetime.Token;
        int failedAttempts = 0;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                IDeliveryTransport? transport = null;
                bool shouldReconnect = true;
                try
                {
                    transport = _transportFactory(_token);
                    lock (_sync)
                    {
                        ObjectDisposedException.ThrowIf(_disposed, this);
                        cancellationToken.ThrowIfCancellationRequested();
                        _connectingTransport = transport;
                    }

                    using var timeout =
                        CancellationTokenSource.CreateLinkedTokenSource(
                            cancellationToken);
                    timeout.CancelAfter(ConnectTimeout);
                    await transport
                        .ConnectAsync(timeout.Token)
                        .ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();

                    byte[] readyFrame;
                    long readyVersion;
                    lock (_sync)
                    {
                        ObjectDisposedException.ThrowIf(_disposed, this);
                        cancellationToken.ThrowIfCancellationRequested();
                        _connectingTransport = null;
                        _transport = transport;
                        (readyFrame, readyVersion) =
                            CreateReadySnapshotCore();
                    }

                    await SendFrameAsync(
                            transport,
                            readyFrame,
                            readyVersion,
                            cancellationToken)
                        .ConfigureAwait(false);

                    firstOutcome.TrySetResult(true);
                    NotifyStatus(
                        "Фоновое получение сообщений активно.");
                    string? failure = await ReceiveLoopAsync(
                            transport,
                            cancellationToken)
                        .ConfigureAwait(false);
                    if (!cancellationToken.IsCancellationRequested
                        && failure is not null)
                    {
                        NotifyStatus(failure);
                    }
                }
                catch (OperationCanceledException)
                    when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (OperationCanceledException)
                {
                    if (!cancellationToken.IsCancellationRequested)
                    {
                        NotifyStatus(
                            "Фоновое получение было прервано. Переподключение…");
                    }
                }
                catch (InvalidDataException)
                {
                    if (!cancellationToken.IsCancellationRequested)
                    {
                        NotifyStatus(
                            "Получен некорректный WebSocket-кадр. Переподключение…");
                    }
                }
                catch (Exception exception) when (
                    IsUnauthorizedFailure(exception))
                {
                    shouldReconnect = false;
                    if (!cancellationToken.IsCancellationRequested)
                    {
                        NotifyStatus(
                            "Сессия истекла. Войдите снова для фонового получения.");
                    }
                }
                catch (Exception exception) when (
                    exception is WebSocketException
                        or IOException
                        or ObjectDisposedException
                        or System.Net.Http.HttpRequestException)
                {
                    if (!cancellationToken.IsCancellationRequested)
                    {
                        NotifyStatus(
                            "WebSocket-соединение потеряно. Переподключение…");
                    }
                }
                catch (Exception)
                {
                    if (!cancellationToken.IsCancellationRequested)
                    {
                        NotifyStatus(
                            "Фоновое получение прервано внутренней ошибкой. Переподключение…");
                    }
                }
                finally
                {
                    lock (_sync)
                    {
                        if (ReferenceEquals(_connectingTransport, transport))
                        {
                            _connectingTransport = null;
                        }

                        if (ReferenceEquals(_transport, transport))
                        {
                            _transport = null;
                        }
                    }

                    if (transport is not null)
                    {
                        transport.Abort();
                        transport.Dispose();
                    }
                }

                if (!shouldReconnect
                    || cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                failedAttempts = Math.Min(failedAttempts + 1, 30);
                TimeSpan retryDelay =
                    ClientReconnectPolicy.CalculateDelay(failedAttempts);
                firstOutcome.TrySetResult(false);
                NotifyStatus(
                    $"Фоновое получение восстанавливается. Повтор через {Math.Ceiling(retryDelay.TotalSeconds)} с.");
                try
                {
                    await _reconnectDelay(retryDelay, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                    when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }
        finally
        {
            if (!firstOutcome.Task.IsCompleted)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    firstOutcome.TrySetCanceled(cancellationToken);
                }
                else
                {
                    firstOutcome.TrySetResult(false);
                }
            }

            lock (_sync)
            {
                if (ReferenceEquals(_lifetime, lifetime))
                {
                    _starting = false;
                }
            }
        }
    }

    private void NotifyStatus(string status)
    {
        Action<string>? handlers = Failed;
        if (handlers is null)
        {
            return;
        }

        foreach (Action<string> handler in handlers.GetInvocationList())
        {
            try
            {
                handler(status);
            }
            catch (Exception exception)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"Не удалось доставить статус фоновой доставки: {exception.GetType().Name}");
            }
        }
    }

    private static bool IsUnauthorizedFailure(Exception exception)
    {
        for (Exception? current = exception;
             current is not null;
             current = current.InnerException)
        {
            if (current is System.Net.Http.HttpRequestException
                {
                    StatusCode: System.Net.HttpStatusCode.Unauthorized
                })
            {
                return true;
            }
        }

        return false;
    }
}

internal interface IDeliveryTransport : IAsyncDisposable
{
    bool IsOpen { get; }

    Task ConnectAsync(CancellationToken cancellationToken);

    Task SendTextAsync(
        ReadOnlyMemory<byte> payload,
        CancellationToken cancellationToken);

    Task<WebSocketReceiveResult> ReceiveAsync(
        ArraySegment<byte> buffer,
        CancellationToken cancellationToken);

    void Abort();

    void Dispose();
}

internal sealed class ClientWebSocketTransport(
    string accessToken,
    Uri endpoint) : IDeliveryTransport
{
    private readonly ClientWebSocket _socket = CreateSocket(accessToken);

    public bool IsOpen => _socket.State == WebSocketState.Open;

    public Task ConnectAsync(CancellationToken cancellationToken)
    {
        return _socket.ConnectAsync(endpoint, cancellationToken);
    }

    public Task SendTextAsync(
        ReadOnlyMemory<byte> payload,
        CancellationToken cancellationToken)
    {
        return _socket
            .SendAsync(
                payload,
                WebSocketMessageType.Text,
                endOfMessage: true,
                cancellationToken)
            .AsTask();
    }

    public Task<WebSocketReceiveResult> ReceiveAsync(
        ArraySegment<byte> buffer,
        CancellationToken cancellationToken)
    {
        return _socket.ReceiveAsync(buffer, cancellationToken);
    }

    public void Abort()
    {
        try
        {
            _socket.Abort();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        _socket.Dispose();
    }

    private static ClientWebSocket CreateSocket(string token)
    {
        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader(
            "Authorization",
            $"Bearer {token}");
        return socket;
    }
}
