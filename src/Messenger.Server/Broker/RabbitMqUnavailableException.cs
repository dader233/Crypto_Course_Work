namespace Messenger.Server.Broker;

public sealed class RabbitMqUnavailableException(
    string message,
    Exception innerException)
    : Exception(message, innerException);
