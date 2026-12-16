using Messenger.Contracts.Delivery;
using Messenger.Server.WebSockets;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Messenger.Server.Broker;

internal interface IRabbitMqDeliveryChannel
{
    Task AcknowledgeAsync(
        ulong deliveryTag,
        CancellationToken cancellationToken);

    Task RejectAsync(
        ulong deliveryTag,
        CancellationToken cancellationToken);
}

internal sealed class RabbitMqDeliveryChannel(
    IChannel channel,
    SemaphoreSlim channelGate) : IRabbitMqDeliveryChannel
{
    public async Task AcknowledgeAsync(
        ulong deliveryTag,
        CancellationToken cancellationToken)
    {
        await channelGate.WaitAsync(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await channel.BasicAckAsync(
                deliveryTag,
                multiple: false,
                cancellationToken: cancellationToken);
        }
        finally
        {
            channelGate.Release();
        }
    }

    public async Task RejectAsync(
        ulong deliveryTag,
        CancellationToken cancellationToken)
    {
        await channelGate.WaitAsync(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await channel.BasicRejectAsync(
                deliveryTag,
                requeue: false,
                cancellationToken: cancellationToken);
        }
        finally
        {
            channelGate.Release();
        }
    }
}

internal sealed class RabbitMqDeliveryProcessor(
    Guid userId,
    WebSocketConnectionHub connectionHub,
    ILogger logger)
{
    public async Task HandleAsync(
        BasicDeliverEventArgs args,
        IRabbitMqDeliveryChannel channel,
        CancellationToken channelCancellationToken)
    {
        if (!DeliveryFrameCodec.TryReadEnvelope(
                args.Body.Span,
                out EncryptedEnvelope? envelope,
                out _)
            || envelope is null
            || envelope.RecipientId != userId)
        {
            logger.LogWarning(
                "Consumer RabbitMQ отклонил повреждённый или чужой конверт пользователя {UserId}.",
                userId);
            await channel.RejectAsync(
                args.DeliveryTag,
                channelCancellationToken);
            return;
        }

        DeliveryResult result;
        try
        {
            result = await connectionHub.DeliverAndWaitForAckAsync(
                userId,
                envelope,
                channelCancellationToken);
        }
        catch (RoomClosedDeliveryException)
        {
            return;
        }
        catch (OperationCanceledException)
            when (channelCancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception exception)
        {
            logger.LogError(
                exception,
                "Не удалось передать сообщение пользователю {UserId} через WebSocket.",
                userId);
            return;
        }

        if (result.Accepted)
        {
            await channel.AcknowledgeAsync(
                args.DeliveryTag,
                channelCancellationToken);
        }
        else
        {
            await channel.RejectAsync(
                args.DeliveryTag,
                channelCancellationToken);
        }
    }
}
