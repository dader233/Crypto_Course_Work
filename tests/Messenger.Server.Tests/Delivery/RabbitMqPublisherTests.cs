using Messenger.Contracts.Delivery;
using Messenger.Server.Broker;
using RabbitMQ.Client;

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
        Assert.True(RabbitMqPublisher.IsBrokerFailure(
            new ObjectDisposedException("channel")));
        Assert.False(RabbitMqPublisher.IsBrokerFailure(
            new InvalidOperationException("Local programming error")));
    }

    [Fact]
    public void CreateMessageProperties_PreservesMessageIdForRetry()
    {
        var envelope = new EncryptedEnvelope(
            "1",
            Guid.Parse("10000000-0000-0000-0000-000000000001"),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            EncryptedPayloadKind.Text,
            null,
            0,
            1,
            Enumerable.Repeat((byte)0x11, 8).ToArray(),
            null,
            Enumerable.Repeat((byte)0x22, 16).ToArray());

        var first = RabbitMqPublisher.CreateMessageProperties(envelope);
        var second = RabbitMqPublisher.CreateMessageProperties(envelope);

        Assert.Equal(envelope.MessageId.ToString(), first.MessageId);
        Assert.Equal(first.MessageId, second.MessageId);
        Assert.Equal(DeliveryModes.Persistent, first.DeliveryMode);
        Assert.Equal("Text", first.Type);
    }
}
