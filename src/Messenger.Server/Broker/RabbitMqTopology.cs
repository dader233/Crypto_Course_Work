using RabbitMQ.Client;

namespace Messenger.Server.Broker;

internal static class RabbitMqTopology
{
    public static string QueueName(Guid roomId, Guid recipientId)
    {
        return $"messenger.room.{roomId:N}.recipient.{recipientId:N}";
    }

    public static IDictionary<string, object?> CreateQueueArguments(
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

    public static async Task DeclareAsync(
        IChannel channel,
        RabbitMqOptions options,
        string queueName,
        CancellationToken cancellationToken)
    {
        await channel.ExchangeDeclareAsync(
            exchange: options.ExchangeName,
            type: ExchangeType.Direct,
            durable: true,
            autoDelete: false,
            arguments: null,
            cancellationToken: cancellationToken);
        await channel.QueueDeclareAsync(
            queue: queueName,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: CreateQueueArguments(options),
            cancellationToken: cancellationToken);
        await channel.QueueBindAsync(
            queue: queueName,
            exchange: options.ExchangeName,
            routingKey: queueName,
            arguments: null,
            cancellationToken: cancellationToken);
    }
}
