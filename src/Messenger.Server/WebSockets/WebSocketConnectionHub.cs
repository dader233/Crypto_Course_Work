using System.Collections.Concurrent;
using System.Net.WebSockets;
using Messenger.Contracts.Delivery;

namespace Messenger.Server.WebSockets;

public sealed class WebSocketConnectionHub
{
    private readonly ConcurrentDictionary<Guid, UserConnections> _users = new();

    internal int ActiveGroupCount => _users.Count;

    public void AddConnection(WebSocketConnection connection)
    {
        while (true)
        {
            UserConnections group = _users.GetOrAdd(
                connection.UserId,
                static userId => new UserConnections(userId));
            lock (group.Sync)
            {
                if (group.Detached)
                {
                    continue;
                }

                group.Connections.Add(connection);
                group.Signal();
                return;
            }
        }
    }

    public void RemoveConnection(WebSocketConnection connection)
    {
        if (!_users.TryGetValue(connection.UserId, out UserConnections? group))
        {
            connection.MarkClosed();
            return;
        }

        lock (group.Sync)
        {
            group.Connections.Remove(connection);
            connection.MarkClosed();
            group.Signal();
            DetachIfEmpty(connection.UserId, group);
        }
    }

    public int CloseSession(Guid sessionId)
    {
        List<WebSocketConnection> matches = [];
        foreach (UserConnections group in _users.Values)
        {
            lock (group.Sync)
            {
                int before = group.Connections.Count;
                for (int index = group.Connections.Count - 1; index >= 0; index--)
                {
                    WebSocketConnection connection = group.Connections[index];
                    if (connection.SessionId != sessionId)
                    {
                        continue;
                    }

                    group.Connections.RemoveAt(index);
                    connection.MarkClosed();
                    matches.Add(connection);
                }

                if (group.Connections.Count != before)
                {
                    group.Signal();
                    DetachIfEmpty(group.UserId, group);
                }
            }
        }

        foreach (WebSocketConnection connection in matches)
        {
            try
            {
                connection.Socket.Abort();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        return matches.Count;
    }

    public int CancelRoom(Guid roomId)
    {
        int canceled = 0;
        foreach (UserConnections group in _users.Values)
        {
            lock (group.Sync)
            {
                foreach (WebSocketConnection connection in group.Connections)
                {
                    if (connection.CancelDeliveryForRoom(roomId))
                    {
                        canceled++;
                    }
                }
            }
        }

        return canceled;
    }

    public void SetReadyRooms(
        WebSocketConnection connection,
        IReadOnlyCollection<Guid> roomIds)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(roomIds);
        if (!_users.TryGetValue(connection.UserId, out UserConnections? group))
        {
            return;
        }

        lock (group.Sync)
        {
            if (group.Detached || !group.Connections.Contains(connection))
            {
                return;
            }

            connection.SetReadyRooms(roomIds);
            group.Signal();
        }
    }

    public async Task<DeliveryResult> DeliverAndWaitForAckAsync(
        Guid userId,
        EncryptedEnvelope envelope,
        CancellationToken cancellationToken)
    {
        byte[] frame = DeliveryFrameCodec.SerializeDelivery(envelope);
        UserConnections group = GetActiveGroup(userId);

        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (group.Detached)
                {
                    group = GetActiveGroup(userId);
                }

                WebSocketConnection? connection = null;
                DeliveryAttempt? attempt = null;
                Task changed;
                bool detached;

                lock (group.Sync)
                {
                    detached = group.Detached;
                    if (!detached)
                    {
                        for (int index = group.Connections.Count - 1; index >= 0; index--)
                        {
                            WebSocketConnection candidate = group.Connections[index];
                            if (candidate.TryBeginDelivery(
                                    envelope,
                                    out DeliveryAttempt candidateAttempt))
                            {
                                connection = candidate;
                                attempt = candidateAttempt;
                                break;
                            }
                        }
                    }

                    changed = detached
                        ? Task.CompletedTask
                        : connection is null
                            ? group.GetChangedTask()
                            : Task.CompletedTask;
                }

                if (detached)
                {
                    group = GetActiveGroup(userId);
                    continue;
                }

                if (connection is null || attempt is null)
                {
                    await changed.WaitAsync(cancellationToken);
                    continue;
                }

                try
                {
                    await connection.SendAsync(frame, cancellationToken);
                    return await attempt.Completion.Task
                        .WaitAsync(cancellationToken);
                }
                catch (RoomClosedDeliveryException)
                {
                    throw;
                }
                catch (OperationCanceledException)
                    when (!cancellationToken.IsCancellationRequested)
                {
                    connection.CancelDelivery();
                }
                catch (Exception exception) when (
                    exception is WebSocketException
                        or IOException
                        or ObjectDisposedException
                        or InvalidOperationException)
                {
                    connection.CancelDelivery();
                    connection.MarkClosed();
                    lock (group.Sync)
                    {
                        group.Signal();
                    }
                }
                finally
                {
                    connection.CancelDelivery();
                }
            }
        }
        finally
        {
            lock (group.Sync)
            {
                DetachIfEmpty(group.UserId, group);
            }
        }
    }

    private UserConnections GetActiveGroup(Guid userId)
    {
        while (true)
        {
            UserConnections group = _users.GetOrAdd(
                userId,
                static id => new UserConnections(id));
            lock (group.Sync)
            {
                if (!group.Detached)
                {
                    return group;
                }
            }
        }
    }

    private void DetachIfEmpty(Guid userId, UserConnections group)
    {
        if (group.Connections.Count != 0 || group.Detached)
        {
            return;
        }

        group.Detached = true;
        ((ICollection<KeyValuePair<Guid, UserConnections>>)_users)
            .Remove(new KeyValuePair<Guid, UserConnections>(userId, group));
    }

    private sealed class UserConnections(Guid userId)
    {
        private TaskCompletionSource? _changed;

        public object Sync { get; } = new();

        public Guid UserId { get; } = userId;

        public List<WebSocketConnection> Connections { get; } = [];

        public bool Detached { get; set; }

        public Task GetChangedTask()
        {
            _changed ??= new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            return _changed.Task;
        }

        public void Signal()
        {
            TaskCompletionSource? changed = _changed;
            _changed = null;
            changed?.TrySetResult();
        }
    }
}
