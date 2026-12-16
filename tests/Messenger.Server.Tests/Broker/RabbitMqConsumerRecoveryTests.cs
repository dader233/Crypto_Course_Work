using System.Reflection;
using Messenger.Server.Broker;
using Messenger.Server.WebSockets;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;

namespace Messenger.Server.Tests.Broker;

public sealed class RabbitMqConsumerRecoveryTests
{
    [Fact]
    public async Task Consumer_ReopensChannelAndRestoresDesiredRooms()
    {
        Guid userId = Guid.NewGuid();
        Guid roomId = Guid.NewGuid();
        var broker = new FakeRabbitState
        {
            FailConsumeAttempts = 1
        };
        var logger = new RecordingLogger();
        broker.Logger = logger;
        int validations = 0;
        int stopped = 0;
        var subscription =
            new RabbitMqDeliveryConsumer.UserSubscription(
                userId,
                _ => Task.FromResult(broker.CreateConnection()),
                new RabbitMqOptions
                {
                    RetryBaseDelayMilliseconds = 1,
                    RetryMaximumDelayMilliseconds = 4
                },
                new WebSocketConnectionHub(),
                scopeFactory: null,
                verifyRoom: (_, _) =>
                {
                    validations++;
                    return Task.FromResult(true);
                },
                logger,
                _ => Interlocked.Increment(ref stopped));

        await subscription.SetRoomsAsync(
            [roomId],
            CancellationToken.None);
        subscription.Start();
        await broker.WaitUntilAsync(
            () => broker.SuccessfulConsumes == 1
                && broker.ChannelsCreated >= 2,
            TimeSpan.FromSeconds(5));
        await subscription.StopAsync();

        Assert.Equal(2, broker.ConnectionsCreated);
        Assert.Equal(2, broker.ChannelsCreated);
        Assert.Equal(2, broker.ConsumeAttempts);
        Assert.Equal(1, broker.SuccessfulConsumes);
        Assert.Equal(2, validations);
        Assert.Equal(1, Volatile.Read(ref stopped));
    }

    public sealed class FakeRabbitState
    {
        private readonly object _sync = new();
        private readonly List<TaskCompletionSource> _waiters = [];
        private IConnection? _connection;
        private IChannel? _channel;
        private int _nextTag;
        private int _connectionsCreated;
        private int _channelsCreated;
        private int _consumeAttempts;
        private int _successfulConsumes;
        private int _failConsumeAttempts;
        private readonly List<string> _calls = [];

        internal RecordingLogger? Logger { get; set; }

        public int FailConsumeAttempts
        {
            get => _failConsumeAttempts;
            set => _failConsumeAttempts = value;
        }

        public int ConnectionsCreated => Volatile.Read(
            ref _connectionsCreated);

        public int ChannelsCreated => Volatile.Read(ref _channelsCreated);

        public int ConsumeAttempts => Volatile.Read(ref _consumeAttempts);

        public int SuccessfulConsumes => Volatile.Read(
            ref _successfulConsumes);

        public void Record(string methodName)
        {
            lock (_sync)
            {
                _calls.Add(methodName);
            }
        }

        public IConnection CreateConnection()
        {
            var proxy = DispatchProxy.Create<IConnection, FakeRabbitProxy>();
            ((FakeRabbitProxy)(object)proxy).State = this;
            lock (_sync)
            {
                _connection = proxy;
                _connectionsCreated++;
                Signal();
            }

            return proxy;
        }

        public IChannel CreateChannel()
        {
            var proxy = DispatchProxy.Create<IChannel, FakeRabbitProxy>();
            ((FakeRabbitProxy)(object)proxy).State = this;
            lock (_sync)
            {
                _channel = proxy;
                _channelsCreated++;
                Signal();
            }

            return proxy;
        }

        public string StartConsume()
        {
            lock (_sync)
            {
                _consumeAttempts++;
                if (_failConsumeAttempts > 0)
                {
                    _failConsumeAttempts--;
                    Signal();
                    throw new TimeoutException(
                        "Тестовый отказ BasicConsume.");
                }

                _successfulConsumes++;
                Signal();
                return $"tag-{++_nextTag}";
            }
        }

        public async Task WaitUntilAsync(
            Func<bool> condition,
            TimeSpan timeout)
        {
            using var cancellation = new CancellationTokenSource(timeout);
            while (true)
            {
                Task waitTask;
                lock (_sync)
                {
                    if (condition())
                    {
                        return;
                    }

                    var waiter = new TaskCompletionSource(
                        TaskCreationOptions.RunContinuationsAsynchronously);
                    _waiters.Add(waiter);
                    waitTask = waiter.Task;
                }

                try
                {
                    await waitTask.WaitAsync(cancellation.Token);
                }
                catch (OperationCanceledException exception)
                {
                    string calls;
                    lock (_sync)
                    {
                        calls = string.Join(", ", _calls);
                    }

                    throw new TimeoutException(
                        $"Состояние не достигнуто. Вызовы: {calls}. Журнал: {string.Join(" | ", Logger?.Messages ?? [])}",
                        exception);
                }
            }
        }

        private void Signal()
        {
            foreach (TaskCompletionSource waiter in _waiters)
            {
                waiter.TrySetResult();
            }

            _waiters.Clear();
        }
    }

    public class FakeRabbitProxy : DispatchProxy
    {
        public FakeRabbitState State { get; set; } = null!;

        protected override object? Invoke(
            MethodInfo? targetMethod,
            object?[]? args)
        {
            if (targetMethod is null)
            {
                return null;
            }

            string name = targetMethod.Name;
            State.Record(name);
            if (name.StartsWith("add_", StringComparison.Ordinal)
                || name.StartsWith("remove_", StringComparison.Ordinal))
            {
                return null;
            }

            if (name == "get_IsOpen")
            {
                return true;
            }

            if (name == "get_IsClosed")
            {
                return false;
            }

            if (name == "CreateConnectionAsync")
            {
                return Complete(
                    targetMethod.ReturnType,
                    State.CreateConnection());
            }

            if (name == "CreateChannelAsync")
            {
                return Complete(
                    targetMethod.ReturnType,
                    State.CreateChannel());
            }

            if (name == "BasicConsumeAsync")
            {
                try
                {
                    return Complete(
                        targetMethod.ReturnType,
                        State.StartConsume());
                }
                catch (Exception exception)
                {
                    return Faulted(
                        targetMethod.ReturnType,
                        exception);
                }
            }

            return Completed(targetMethod.ReturnType);
        }

        private static object Completed(Type returnType)
        {
            if (returnType == typeof(void))
            {
                return null!;
            }

            if (returnType == typeof(Task))
            {
                return Task.CompletedTask;
            }

            if (returnType == typeof(ValueTask))
            {
                return ValueTask.CompletedTask;
            }

            if (returnType.IsGenericType
                && returnType.GetGenericTypeDefinition() == typeof(Task<>))
            {
                return Complete(returnType, null);
            }

            if (returnType.IsGenericType
                && returnType.GetGenericTypeDefinition()
                    == typeof(ValueTask<>))
            {
                return Complete(returnType, null);
            }

            return returnType.IsValueType
                ? Activator.CreateInstance(returnType)!
                : null!;
        }

        private static object Complete(Type returnType, object? value)
        {
            if (returnType.IsGenericType
                && returnType.GetGenericTypeDefinition() == typeof(Task<>))
            {
                Type resultType = returnType.GetGenericArguments()[0];
                return typeof(Task)
                    .GetMethod(nameof(Task.FromResult))!
                    .MakeGenericMethod(resultType)
                    .Invoke(null, [value])!;
            }

            if (returnType.IsGenericType
                && returnType.GetGenericTypeDefinition()
                    == typeof(ValueTask<>))
            {
                Type resultType = returnType.GetGenericArguments()[0];
                return typeof(ValueTask)
                    .GetMethods()
                    .Single(method =>
                        method.Name == nameof(ValueTask.FromResult)
                        && method.IsGenericMethod)
                    .MakeGenericMethod(resultType)
                    .Invoke(null, [value])!;
            }

            return Completed(returnType);
        }

        private static object Faulted(Type returnType, Exception exception)
        {
            if (returnType.IsGenericType
                && returnType.GetGenericTypeDefinition() == typeof(Task<>))
            {
                Type resultType = returnType.GetGenericArguments()[0];
                return typeof(Task)
                    .GetMethods()
                    .Single(method =>
                        method.Name == nameof(Task.FromException)
                        && method.IsGenericMethod)
                    .MakeGenericMethod(resultType)
                    .Invoke(null, [exception])!;
            }

            if (returnType.IsGenericType
                && returnType.GetGenericTypeDefinition()
                    == typeof(ValueTask<>))
            {
                Type resultType = returnType.GetGenericArguments()[0];
                object task = typeof(Task)
                    .GetMethods()
                    .Single(method =>
                        method.Name == nameof(Task.FromException)
                        && method.IsGenericMethod)
                    .MakeGenericMethod(resultType)
                    .Invoke(null, [exception])!;
                return Activator.CreateInstance(returnType, task)!;
            }

            return Task.FromException(exception);
        }
    }

    public sealed class RecordingLogger : ILogger
    {
        private readonly object _sync = new();
        private readonly List<string> _messages = [];

        public IReadOnlyList<string> Messages
        {
            get
            {
                lock (_sync)
                {
                    return _messages.ToArray();
                }
            }
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            return null;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return true;
        }

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            lock (_sync)
            {
                _messages.Add(
                    $"{exception?.GetType().Name}: {exception?.Message}; {formatter(state, exception)}");
            }
        }
    }
}
