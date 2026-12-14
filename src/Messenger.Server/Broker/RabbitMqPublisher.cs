using System.Text.Json;
using Messenger.Server.Delivery;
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
        return $"messenger.room.{roomId:N}.recipient.{recipientId:N}";
    }

    public async Task PublishAsync(
        Guid roomId,
        Guid recipientId,
        StoredCiphertextEnvelope envelope,
        CancellationToken cancellationToken)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(envelope);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            IChannel channel = await GetChannelAsync(cancellationToken);
            string queueName = QueueName(roomId, recipientId);
            await DeclareTopologyAsync(channel, queueName, cancellationToken);

            var properties = new BasicProperties
            {
                ContentType = "application/json",
                DeliveryMode = DeliveryModes.Persistent,
                MessageId = envelope.MessageId.ToString(),
                Type = envelope.Kind.ToString(),
                Timestamp = new AmqpTimestamp(
                    DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            };
            await channel.BasicPublishAsync(
                exchange: _options.ExchangeName,
                routingKey: queueName,
                mandatory: true,
                basicProperties: properties,
                body: body,
                cancellationToken: cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (IsBrokerFailure(exception))
        {
            logger.LogWarning(
                "RabbitMQ недоступен при публикации сообщения {MessageId}.",
                envelope.MessageId);
            await ResetConnectionAsync();
            throw new RabbitMqUnavailableException(
                "Брокер сообщений недоступен.",
                exception);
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
            string[] queueNames =
            [
                QueueName(roomId, creatorId),
                QueueName(roomId, partnerId)
            ];

            foreach (string queueName in queueNames)
            {
                IChannel channel = await GetChannelAsync(cancellationToken);
                try
                {
                    await channel.QueueDeleteAsync(
                        queue: queueName,
                        ifUnused: false,
                        ifEmpty: false,
                        noWait: false,
                        cancellationToken: cancellationToken);
                }
                catch (OperationInterruptedException exception)
                    when (exception.ShutdownReason?.ReplyCode == 404)
                {
                    await ResetConnectionAsync();
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (IsBrokerFailure(exception))
        {
            logger.LogWarning(
                "Не удалось удалить очереди комнаты {RoomId}.",
                roomId);
            await ResetConnectionAsync();
            throw new RabbitMqUnavailableException(
                "Брокер сообщений недоступен.",
                exception);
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

    private async Task DeclareTopologyAsync(
        IChannel channel,
        string queueName,
        CancellationToken cancellationToken)
    {
        await channel.ExchangeDeclareAsync(
            exchange: _options.ExchangeName,
            type: ExchangeType.Direct,
            durable: true,
            autoDelete: false,
            arguments: null,
            cancellationToken: cancellationToken);

        IDictionary<string, object?> queueArguments =
            CreateQueueArguments(_options);
        await channel.QueueDeclareAsync(
            queue: queueName,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: queueArguments,
            cancellationToken: cancellationToken);
        await channel.QueueBindAsync(
            queue: queueName,
            exchange: _options.ExchangeName,
            routingKey: queueName,
            arguments: null,
            cancellationToken: cancellationToken);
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

    internal static IDictionary<string, object?> CreateQueueArguments(
        RabbitMqOptions options)
    {
        return new Dictionary<string, object?>
        {
            ["x-message-ttl"] = options.QueueTtlMilliseconds,
            ["x-max-length"] = options.MaximumQueueLength,
            ["x-overflow"] = "reject-publish",
            ["x-single-active-consumer"] = true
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
            or TimeoutException
            or OperationCanceledException;
    }
}
