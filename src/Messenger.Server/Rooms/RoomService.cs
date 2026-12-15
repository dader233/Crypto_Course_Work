using Messenger.Contracts.Rooms;
using Messenger.Server.Broker;
using Messenger.Server.Contacts;
using Messenger.Server.Persistence;
using Messenger.Server.WebSockets;
using Microsoft.EntityFrameworkCore;

namespace Messenger.Server.Rooms;

public sealed class RoomService(
    MessengerDbContext database,
    RabbitMqPublisher publisher,
    WebSocketConnectionHub connectionHub,
    ILogger<RoomService> logger)
{
    public async Task<RoomResult<RoomResponse>> CreateAsync(
        Guid creatorId,
        CreateRoomRequest request,
        CancellationToken cancellationToken)
    {
        if (request.PartnerId == creatorId)
        {
            return InvalidInput<RoomResponse>(
                "Нельзя создать секретный чат с самим собой.");
        }

        if (!IsValidPublicKey(request.CreatorPublicKey))
        {
            return InvalidInput<RoomResponse>(
                "Публичный ключ DH должен содержать 256 ненулевых байтов.");
        }

        if (!Enum.IsDefined(request.Algorithm)
            || !Enum.IsDefined(request.Mode)
            || !Enum.IsDefined(request.Padding))
        {
            return InvalidInput<RoomResponse>(
                "Выбранные параметры шифрования не поддерживаются.");
        }

        if (!Room.AreValidCryptoParameters(
                request.Algorithm,
                request.KeySizeBytes,
                request.Rounds))
        {
            return InvalidInput<RoomResponse>(
                "Размер ключа или число раундов не поддерживаются выбранным алгоритмом.");
        }

        (Guid lowId, Guid highId) =
            ContactRelationship.CanonicalPair(creatorId, request.PartnerId);
        bool isAcceptedContact = await database.Contacts.AnyAsync(
            contact =>
                contact.UserLowId == lowId
                && contact.UserHighId == highId
                && contact.Status == ContactRequestStatus.Accepted,
            cancellationToken);
        if (!isAcceptedContact)
        {
            return Conflict<RoomResponse>(
                "Создать комнату можно только с подтверждённым контактом.");
        }

        Room room = Room.Create(
            creatorId,
            request.PartnerId,
            request.CreatorPublicKey,
            request.Algorithm,
            request.Mode,
            request.Padding,
            DateTimeOffset.UtcNow,
            request.KeySizeBytes,
            request.Rounds);
        database.Rooms.Add(room);
        await database.SaveChangesAsync(cancellationToken);
        return Success(ToResponse(room));
    }

    public async Task<IReadOnlyList<RoomResponse>> GetPendingAsync(
        Guid currentUserId,
        CancellationToken cancellationToken)
    {
        List<Room> rooms = await database.Rooms
            .AsNoTracking()
            .Where(room =>
                room.PartnerId == currentUserId
                && room.Status == RoomStatus.Pending)
            .OrderBy(room => room.CreatedAtUtc)
            .ToListAsync(cancellationToken);
        return rooms.Select(ToResponse).ToArray();
    }

    public async Task<IReadOnlyList<RoomResponse>> GetActiveAsync(
        Guid currentUserId,
        CancellationToken cancellationToken)
    {
        List<Room> rooms = await database.Rooms
            .AsNoTracking()
            .Where(room =>
                room.Status == RoomStatus.Active
                && (room.CreatorId == currentUserId
                    || room.PartnerId == currentUserId))
            .OrderBy(room => room.CreatedAtUtc)
            .ToListAsync(cancellationToken);
        return rooms.Select(ToResponse).ToArray();
    }

    public async Task<RoomResult<RoomResponse>> JoinAsync(
        Guid currentUserId,
        Guid roomId,
        JoinRoomRequest request,
        CancellationToken cancellationToken)
    {
        if (!IsValidPublicKey(request.PartnerPublicKey))
        {
            return InvalidInput<RoomResponse>(
                "Публичный ключ DH должен содержать 256 ненулевых байтов.");
        }

        Room? room = await database.Rooms
            .SingleOrDefaultAsync(item => item.Id == roomId, cancellationToken);
        if (room is null)
        {
            return NotFound<RoomResponse>("Комната не найдена.");
        }

        if (room.PartnerId != currentUserId)
        {
            return Forbidden<RoomResponse>(
                "Подключиться к ожидающей комнате может только приглашённый партнёр.");
        }

        if (room.Status == RoomStatus.Closed)
        {
            return Conflict<RoomResponse>("Комната уже закрыта.");
        }

        try
        {
            if (!room.Join(currentUserId, request.PartnerPublicKey, DateTimeOffset.UtcNow))
            {
                return Conflict<RoomResponse>("Комната недоступна для подключения.");
            }
        }
        catch (InvalidOperationException exception)
        {
            return Conflict<RoomResponse>(exception.Message);
        }

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            return Success(ToResponse(room));
        }
        catch (DbUpdateConcurrencyException)
        {
            Room? current = await database.Rooms
                .AsNoTracking()
                .SingleOrDefaultAsync(item => item.Id == roomId, cancellationToken);
            if (current is { Status: RoomStatus.Active, PartnerPublicKey: not null }
                && current.PartnerPublicKey.AsSpan().SequenceEqual(request.PartnerPublicKey))
            {
                return Success(ToResponse(current));
            }

            return Conflict<RoomResponse>(
                "Комната уже изменена другим запросом. Обновите её состояние.");
        }
    }

    public Task<RoomResult<RoomResponse>> ConnectAsync(
        Guid currentUserId,
        Guid roomId,
        CancellationToken cancellationToken)
    {
        return SetConnectedAsync(
            currentUserId,
            roomId,
            connected: true,
            cancellationToken);
    }

    public Task<RoomResult<RoomResponse>> DisconnectAsync(
        Guid currentUserId,
        Guid roomId,
        CancellationToken cancellationToken)
    {
        return SetConnectedAsync(
            currentUserId,
            roomId,
            connected: false,
            cancellationToken);
    }

    public async Task<RoomResult<RoomResponse>> CloseAsync(
        Guid currentUserId,
        Guid roomId,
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
            return NotFound<RoomResponse>("Комната не найдена.");
        }

        if (room.CreatorId != currentUserId)
        {
            return Forbidden<RoomResponse>(
                "Закрыть комнату может только её создатель.");
        }

        room.Close(currentUserId, DateTimeOffset.UtcNow);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await publisher.DeleteRoomQueuesAsync(
                room.Id,
                room.CreatorId,
                room.PartnerId,
                cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            connectionHub.CancelRoom(room.Id);
            return Success(ToResponse(room));
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict<RoomResponse>(
                "Комната уже изменена другим запросом. Обновите её состояние.");
        }
        catch (RabbitMqUnavailableException exception)
        {
            logger.LogWarning(
                exception,
                "Не удалось закрыть комнату {RoomId}: очередь не очищена.",
                room.Id);
            return new RoomResult<RoomResponse>(
                RoomResultStatus.Unavailable,
                default,
                "Брокер сообщений недоступен. Повторите закрытие комнаты.");
        }
    }

    private async Task<RoomResult<RoomResponse>> SetConnectedAsync(
        Guid currentUserId,
        Guid roomId,
        bool connected,
        CancellationToken cancellationToken)
    {
        Room? room = await database.Rooms
            .SingleOrDefaultAsync(item => item.Id == roomId, cancellationToken);
        if (room is null)
        {
            return NotFound<RoomResponse>("Комната не найдена.");
        }

        if (!room.IsParticipant(currentUserId))
        {
            return Forbidden<RoomResponse>("Пользователь не участвует в комнате.");
        }

        if (room.Status != RoomStatus.Active)
        {
            return Conflict<RoomResponse>(
                "Подключаться и отключаться можно только у активной комнаты.");
        }

        room.SetConnected(currentUserId, connected);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            return Success(ToResponse(room));
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict<RoomResponse>(
                "Комната уже изменена другим запросом. Обновите её состояние.");
        }
    }

    private static RoomResponse ToResponse(Room room)
    {
        return new RoomResponse(
            room.Id,
            room.CreatorId,
            room.PartnerId,
            room.CreatorPublicKey,
            room.PartnerPublicKey,
            room.Algorithm,
            room.Mode,
            room.Padding,
            room.Status,
            room.CreatorConnected,
            room.PartnerConnected,
            room.CreatedAtUtc,
            room.ActivatedAtUtc,
            room.ClosedAtUtc,
            room.KeySizeBytes,
            room.Rounds);
    }

    private static bool IsValidPublicKey(byte[]? publicKey)
    {
        return publicKey is not null
            && publicKey.Length == Room.PublicKeySizeBytes
            && publicKey.AsSpan().IndexOfAnyExcept((byte)0) >= 0;
    }

    private static RoomResult<T> Success<T>(T value)
    {
        return new RoomResult<T>(RoomResultStatus.Success, value);
    }

    private static RoomResult<T> InvalidInput<T>(string error)
    {
        return new RoomResult<T>(RoomResultStatus.InvalidInput, default, error);
    }

    private static RoomResult<T> NotFound<T>(string error)
    {
        return new RoomResult<T>(RoomResultStatus.NotFound, default, error);
    }

    private static RoomResult<T> Conflict<T>(string error)
    {
        return new RoomResult<T>(RoomResultStatus.Conflict, default, error);
    }

    private static RoomResult<T> Forbidden<T>(string error)
    {
        return new RoomResult<T>(RoomResultStatus.Forbidden, default, error);
    }
}
