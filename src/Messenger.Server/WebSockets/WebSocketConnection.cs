using System.Net.WebSockets;
using Messenger.Contracts.Delivery;

namespace Messenger.Server.WebSockets;

public sealed class WebSocketConnection(
    Guid userId,
    Guid sessionId,
    WebSocket socket,
    DateTimeOffset sessionExpiresAtUtc)
{
    private readonly object _sync = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly HashSet<Guid> _readyRooms = [];
    private DeliveryAttempt? _pending;
    private DeliveryAck? _lastAcknowledged;
    private bool _closed;

    public Guid Id { get; } = Guid.NewGuid();

    public Guid UserId { get; } = userId;

    public Guid SessionId { get; } = sessionId;

    public WebSocket Socket { get; } = socket;

    public DateTimeOffset SessionExpiresAtUtc { get; } = sessionExpiresAtUtc;

    public bool IsOpen
    {
        get
        {
            lock (_sync)
            {
                return !_closed
                    && DateTimeOffset.UtcNow < SessionExpiresAtUtc
                    && Socket.State == WebSocketState.Open;
            }
        }
    }

    public bool TryBeginDelivery(EncryptedEnvelope envelope, out DeliveryAttempt attempt)
    {
        lock (_sync)
        {
            if (_closed
                || DateTimeOffset.UtcNow >= SessionExpiresAtUtc
                || _pending is not null
                || !_readyRooms.Contains(envelope.RoomId)
                || Socket.State != WebSocketState.Open)
            {
                attempt = null!;
                return false;
            }

            attempt = new DeliveryAttempt(envelope);
            _pending = attempt;
            return true;
        }
    }

    public async Task SendAsync(byte[] frame, CancellationToken cancellationToken)
    {
        await _sendLock.WaitAsync(cancellationToken);
        try
        {
            if (!IsOpen)
            {
                throw new WebSocketException("WebSocket-соединение уже закрыто.");
            }

            await Socket.SendAsync(
                frame,
                WebSocketMessageType.Text,
                endOfMessage: true,
                cancellationToken);
        }
        catch
        {
            CancelDelivery();
            throw;
        }
        finally
        {
            _sendLock.Release();
        }
    }

    public bool TryAcknowledge(DeliveryAck ack)
    {
        lock (_sync)
        {
            if (_pending is { } pending
                && pending.Request.RoomId == ack.RoomId
                && pending.Request.MessageId == ack.MessageId
                && pending.Request.FragmentIndex == ack.FragmentIndex)
            {
                _pending = null;
                _lastAcknowledged = ack;
                pending.Completion.TrySetResult(new DeliveryResult(
                    ack.RoomId,
                    ack.MessageId,
                    ack.FragmentIndex,
                    Accepted: true));
                return true;
            }

            return _lastAcknowledged == ack;
        }
    }

    public bool TryReject(DeliveryReject rejection)
    {
        lock (_sync)
        {
            if (_pending is not { } pending
                || pending.Request.RoomId != rejection.RoomId
                || pending.Request.MessageId != rejection.MessageId
                || pending.Request.FragmentIndex != rejection.FragmentIndex)
            {
                return false;
            }

            _pending = null;
            pending.Completion.TrySetResult(new DeliveryResult(
                rejection.RoomId,
                rejection.MessageId,
                rejection.FragmentIndex,
                Accepted: false));
            return true;
        }
    }

    public void SetReadyRooms(IEnumerable<Guid> roomIds)
    {
        ArgumentNullException.ThrowIfNull(roomIds);
        var ready = roomIds.ToHashSet();
        lock (_sync)
        {
            _readyRooms.Clear();
            _readyRooms.UnionWith(ready);
            if (_pending is { } pending
                && !_readyRooms.Contains(pending.Request.RoomId))
            {
                _pending = null;
                pending.Completion.TrySetCanceled();
            }
        }
    }

    public bool IsReadyForRoom(Guid roomId)
    {
        lock (_sync)
        {
            return !_closed && _readyRooms.Contains(roomId);
        }
    }

    public void CancelDelivery()
    {
        lock (_sync)
        {
            DeliveryAttempt? pending = _pending;
            _pending = null;
            pending?.Completion.TrySetCanceled();
        }
    }

    public bool CancelDeliveryForRoom(Guid roomId)
    {
        lock (_sync)
        {
            if (_pending is not { } pending
                || pending.Request.RoomId != roomId)
            {
                return false;
            }

            _pending = null;
            pending.Completion.TrySetException(
                new RoomClosedDeliveryException(roomId));
            return true;
        }
    }

    public void MarkClosed()
    {
        lock (_sync)
        {
            _closed = true;
            DeliveryAttempt? pending = _pending;
            _pending = null;
            pending?.Completion.TrySetCanceled();
        }
    }
}

public sealed class RoomClosedDeliveryException(Guid roomId)
    : Exception($"Комната {roomId} закрыта до подтверждения доставки.");

public sealed class DeliveryAttempt(EncryptedEnvelope request)
{
    public EncryptedEnvelope Request { get; } = request;

    public TaskCompletionSource<DeliveryResult> Completion { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}

public sealed record DeliveryResult(
    Guid RoomId,
    Guid MessageId,
    int FragmentIndex,
    bool Accepted);
