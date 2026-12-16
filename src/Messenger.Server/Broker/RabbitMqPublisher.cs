using System.Text.Json;
using Messenger.Contracts.Delivery;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace Messenger.Server.Broker;

public sealed class RabbitMqPublisher(
    IOptions<RabbitMqOptions> options,
    ILogger<RabbitMqPublisher> logger)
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
        TopologyRecoveryEnabled = true
    };
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IConnection? _connection;
    private IChannel? _channel;
    private bool _disposed;

    public static string QueueName(Guid roomId, Guid recipientId)
    {
        return RabbitMqTopology.QueueName(roomId, recipientId);
    }

    public async Task PublishAsync(
        Guid roomId,
        Guid recipientId,
        EncryptedEnvelope envelope,
        CancellationToken cancellationToken)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(
            envelope,
            DeliveryJson.Options);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            try
            {
                await RabbitMqRecovery.ExecuteFiniteAsync(
                    Math.Clamp(_options.OperationAttempts, 1, 5),
                    async token =>
                    {
                        IChannel channel = await GetChannelAsync(token);
                        string queueName = QueueName(roomId, recipientId);
                        await RabbitMqTopology.DeclareAsync(
                            channel,
                            _options,
                            queueName,
                            token);
                        await channel.BasicPublishAsync(
                            exchange: _options.ExchangeName,
                            routingKey: queueName,
                            mandatory: true,
                            basicProperties: CreateMessageProperties(
                                envelope),
                            body: body,
                            cancellationToken: token);
                    },
                    IsBrokerFailure,
                    async (attempt, exception, retryDelay) =>
                    {
                        LogRetryFailure(
                            exception,
                            envelope.MessageId,
                            attempt,
                            retryDelay);
                        await ResetConnectionAsync();
                    },
                    attempt => RabbitMqRecovery.CalculateDelay(
                        attempt,
                        _options),
                    cancellationToken);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (IsBrokerFailure(exception))
            {
                throw new RabbitMqUnavailableException(
                    "Брокер сообщений недоступен.",
                    exception);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeleteRoomQueuesAsync(
        Guid roomId,
        Guid creatorId,
        Guid partnerId,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            try
            {
                await RabbitMqRecovery.ExecuteFiniteAsync(
                    Math.Clamp(_options.OperationAttempts, 1, 5),
                    async token =>
                    {
                        string[] queueNames =
                        [
                            QueueName(roomId, creatorId),
                            QueueName(roomId, partnerId)
                        ];

                        foreach (string queueName in queueNames)
                        {
                            IChannel channel =
                                await GetChannelAsync(token);
                            try
                            {
                                await channel.QueueDeleteAsync(
                                    queue: queueName,
                                    ifUnused: false,
                                    ifEmpty: false,
                                    noWait: false,
                                    cancellationToken: token);
                            }
                            catch (OperationInterruptedException exception)
                                when (exception.ShutdownReason?.ReplyCode == 404)
                            {
                                await ResetConnectionAsync();
                            }
                        }
                    },
                    IsBrokerFailure,
                    async (attempt, exception, retryDelay) =>
                    {
                        LogRetryFailure(
                            exception,
                            roomId,
                            attempt,
                            retryDelay);
                        await ResetConnectionAsync();
                    },
                    attempt => RabbitMqRecovery.CalculateDelay(
                        attempt,
                        _options),
                    cancellationToken);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (IsBrokerFailure(exception))
            {
                throw new RabbitMqUnavailableException(
                    "Брокер сообщений недоступен.",
                    exception);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            await ResetConnectionAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<IChannel> GetChannelAsync(CancellationToken cancellationToken)
    {
        if (_connection is { IsOpen: true } && _channel is { IsOpen: true })
        {
            return _channel;
        }

        await ResetConnectionAsync();
        _connection = await _factory.CreateConnectionAsync(
            clientProvidedName: "messenger-server",
            cancellationToken: cancellationToken);
        var channelOptions = new CreateChannelOptions(
            publisherConfirmationsEnabled: true,
            publisherConfirmationTrackingEnabled: true);
        _channel = await _connection.CreateChannelAsync(
            channelOptions,
            cancellationToken);
        return _channel;
    }

    private async Task ResetConnectionAsync()
    {
        IChannel? channel = Interlocked.Exchange(ref _channel, null);
        if (channel is not null)
        {
            try
            {
                using var timeout = new CancellationTokenSource(
                    TimeSpan.FromSeconds(2));
                await channel.AbortAsync(timeout.Token);
            }
            catch (Exception exception)
            {
                logger.LogDebug(
                    exception,
                    "Не удалось штатно прервать канал RabbitMQ.");
            }
            finally
            {
                channel.Dispose();
            }
        }

        IConnection? connection = Interlocked.Exchange(ref _connection, null);
        if (connection is not null)
        {
            try
            {
                await connection.AbortAsync(TimeSpan.FromSeconds(5));
            }
            catch (Exception exception)
            {
                logger.LogDebug(
                    exception,
                    "Не удалось штатно прервать соединение с RabbitMQ.");
            }
            finally
            {
                connection.Dispose();
            }
        }
    }

    private void LogRetryFailure(
        Exception exception,
        Guid subjectId,
        int attempt,
        TimeSpan retryDelay)
    {
        if (retryDelay > TimeSpan.Zero)
        {
            logger.LogWarning(
                exception,
                "Операция RabbitMQ для {SubjectId} завершилась ошибкой. Попытка {Attempt}; повтор через {RetryDelay}.",
                subjectId,
                attempt,
                retryDelay);
        }
        else
        {
            logger.LogWarning(
                exception,
                "Операция RabbitMQ для {SubjectId} завершилась ошибкой. Попытка {Attempt}; повторы исчерпаны.",
                subjectId,
                attempt);
        }
    }

    internal static IDictionary<string, object?> CreateQueueArguments(
        RabbitMqOptions options)
    {
        return RabbitMqTopology.CreateQueueArguments(options);
    }

    internal static BasicProperties CreateMessageProperties(
        EncryptedEnvelope envelope)
    {
        return new BasicProperties
        {
            ContentType = "application/json",
            DeliveryMode = DeliveryModes.Persistent,
            MessageId = envelope.MessageId.ToString(),
            Type = envelope.Kind.ToString(),
            Timestamp = new AmqpTimestamp(
                DateTimeOffset.UtcNow.ToUnixTimeSeconds())
        };
    }

    internal static bool IsBrokerFailure(Exception exception)
    {
        return exception is BrokerUnreachableException
            or AlreadyClosedException
            or PublishException
            or OperationInterruptedException
            or AuthenticationFailureException
            or ConnectFailureException
            or IOException
            or ObjectDisposedException
            or TimeoutException
            or OperationCanceledException;
    }
}
