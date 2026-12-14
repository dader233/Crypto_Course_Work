namespace Messenger.Server.Broker;

public sealed class RabbitMqOptions
{
    public const string SectionName = "RabbitMq";

    public string HostName { get; init; } = "localhost";

    public int Port { get; init; } = 5672;

    public string UserName { get; init; } = "messenger";

    public string Password { get; init; } = string.Empty;

    public string VirtualHost { get; init; } = "/";

    public string ExchangeName { get; init; } = "messenger.delivery";

    public int QueueTtlMilliseconds { get; init; } = 86_400_000;

    public int MaximumQueueLength { get; init; } = 1000;
}
