using Messenger.Contracts.Delivery;
using Messenger.Contracts.Rooms;
using Messenger.Server.Broker;
using Messenger.Server.Persistence;
using Messenger.Server.Rooms;
using Microsoft.EntityFrameworkCore;

namespace Messenger.Server.Delivery;

public sealed class EncryptedDeliveryService(
    MessengerDbContext database,
    RabbitMqPublisher publisher,
    RabbitMqDeliveryConsumer consumer,
    ILogger<EncryptedDeliveryService> logger)
{
    public async Task<EncryptedDeliveryResult<PublishEncryptedChunkResponse>> PublishAsync(
        Guid currentUserId,
        Guid roomId,
        PublishEncryptedChunkRequest request,
        CancellationToken cancellationToken)
    {
        await using var transaction =
            await database.Database.BeginTransactionAsync(cancellationToken);
        Room? room = await RoomRowLock.FindAsync(
            database,
            roomId,
            cancellationToken);
        if (room is null)
        {
            return Failure<PublishEncryptedChunkResponse>(
                EncryptedDeliveryResultStatus.NotFound,
                "Комната не найдена.");
        }

        if (!room.IsParticipant(currentUserId))
        {
            return Failure<PublishEncryptedChunkResponse>(
                EncryptedDeliveryResultStatus.Forbidden,
                "Пользователь не участвует в комнате.");
        }

        if (room.Status != RoomStatus.Active)
        {
            return Failure<PublishEncryptedChunkResponse>(
                EncryptedDeliveryResultStatus.Conflict,
                "Отправлять данные можно только в активную комнату.");
        }

        if (!EncryptedChunkValidator.TryValidate(request, room, out string error))
        {
            return Failure<PublishEncryptedChunkResponse>(
                EncryptedDeliveryResultStatus.InvalidInput,
                error);
        }

        Guid recipientId = currentUserId == room.CreatorId
            ? room.PartnerId
            : room.CreatorId;
        var envelope = new EncryptedEnvelope(
            "1",
            request.MessageId,
            room.Id,
            currentUserId,
            recipientId,
            request.Kind,
            request.TransferId,
            request.FragmentIndex,
            request.FragmentCount,
            request.InitializationVector,
            request.Delta is { Length: > 0 } ? request.Delta : null,
            request.Ciphertext);

        consumer.EnsureRoom(recipientId, room.Id);

        try
        {
            await publisher.PublishAsync(
                room.Id,
                recipientId,
                envelope,
                cancellationToken);
        }
        catch (RabbitMqUnavailableException exception)
        {
            logger.LogWarning(
                exception,
                "Не удалось опубликовать шифротекст {MessageId} комнаты {RoomId}.",
                request.MessageId,
                room.Id);
            return new EncryptedDeliveryResult<PublishEncryptedChunkResponse>(
                EncryptedDeliveryResultStatus.Unavailable,
                default,
                "Брокер сообщений недоступен. Повторите отправку.");
        }

        await transaction.CommitAsync(cancellationToken);
        return new EncryptedDeliveryResult<PublishEncryptedChunkResponse>(
            EncryptedDeliveryResultStatus.Success,
            new PublishEncryptedChunkResponse(request.MessageId, "queued"));
    }

    private static EncryptedDeliveryResult<T> Failure<T>(
        EncryptedDeliveryResultStatus status,
        string error)
    {
        return new EncryptedDeliveryResult<T>(status, default, error);
    }
}
