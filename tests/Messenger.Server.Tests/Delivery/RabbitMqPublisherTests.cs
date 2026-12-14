using Messenger.Server.Broker;

namespace Messenger.Server.Tests.Delivery;

public sealed class RabbitMqPublisherTests
{
    [Fact]
    public void QueueName_DependsOnRoomAndRecipientAndFitsBrokerLimit()
    {
        Guid roomId = Guid.Parse("10000000-0000-0000-0000-000000000000");
        Guid firstRecipient = Guid.Parse("20000000-0000-0000-0000-000000000000");
        Guid secondRecipient = Guid.Parse("30000000-0000-0000-0000-000000000000");

        string first = RabbitMqPublisher.QueueName(roomId, firstRecipient);

        Assert.Equal(first, RabbitMqPublisher.QueueName(roomId, firstRecipient));
        Assert.NotEqual(first, RabbitMqPublisher.QueueName(roomId, secondRecipient));
        Assert.True(first.Length <= 255);
    }

    [Fact]
    public void CreateQueueArguments_RejectsPublishInsteadOfDroppingOldMessages()
    {
        IDictionary<string, object?> arguments =
            RabbitMqPublisher.CreateQueueArguments(new RabbitMqOptions
            {
                QueueTtlMilliseconds = 1234,
                MaximumQueueLength = 77
            });

        Assert.Equal(1234, arguments["x-message-ttl"]);
        Assert.Equal(77, arguments["x-max-length"]);
        Assert.Equal("reject-publish", arguments["x-overflow"]);
        Assert.Equal(true, arguments["x-single-active-consumer"]);
    }

    [Fact]
    public void IsBrokerFailure_TreatsInternalTimeoutAsUnavailable()
    {
        Assert.True(RabbitMqPublisher.IsBrokerFailure(
            new OperationCanceledException("RabbitMQ continuation timeout")));
        Assert.True(RabbitMqPublisher.IsBrokerFailure(new TimeoutException()));
        Assert.False(RabbitMqPublisher.IsBrokerFailure(
            new InvalidOperationException("Local programming error")));
    }
}
