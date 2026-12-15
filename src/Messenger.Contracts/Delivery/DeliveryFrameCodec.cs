using System.Text.Json;

namespace Messenger.Contracts.Delivery;

public static class DeliveryFrameCodec
{
    public const int MaximumControlFrameBytes = 16 * 1024;
    public const int MaximumAckFrameBytes = MaximumControlFrameBytes;
    public const int MaximumDeliveryFrameBytes = 2 * 1024 * 1024;
    public const int MaximumReadyRoomCount = 256;

    public static byte[] SerializeDelivery(EncryptedEnvelope envelope)
    {
        return JsonSerializer.SerializeToUtf8Bytes(
            new DeliveryFrame(
                DeliveryFrameTypes.Delivery,
                Delivery: envelope),
            DeliveryJson.Options);
    }

    public static byte[] SerializeAck(DeliveryAck ack)
    {
        return JsonSerializer.SerializeToUtf8Bytes(
            new DeliveryFrame(
                DeliveryFrameTypes.Ack,
                Ack: ack),
            DeliveryJson.Options);
    }

    public static byte[] SerializeReady(IReadOnlyCollection<Guid> roomIds)
    {
        ArgumentNullException.ThrowIfNull(roomIds);
        Guid[] copied = roomIds.ToArray();
        ValidateReadyRoomIds(copied);
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(
            new DeliveryFrame(
                DeliveryFrameTypes.Ready,
                Ready: new DeliveryReady(copied)),
            DeliveryJson.Options);
        if (payload.Length > MaximumControlFrameBytes)
        {
            throw new ArgumentException(
                "Список готовых комнат превышает допустимый размер кадра.",
                nameof(roomIds));
        }

        return payload;
    }

    public static byte[] SerializeReject(DeliveryReject rejection)
    {
        ArgumentNullException.ThrowIfNull(rejection);
        ValidateNotice(rejection.RoomId, rejection.MessageId, rejection.FragmentIndex);
        return JsonSerializer.SerializeToUtf8Bytes(
            new DeliveryFrame(
                DeliveryFrameTypes.Reject,
                Reject: rejection),
            DeliveryJson.Options);
    }

    public static bool TryReadEnvelope(
        ReadOnlySpan<byte> payload,
        out EncryptedEnvelope? envelope,
        out string error)
    {
        envelope = null;
        error = string.Empty;
        if (payload.IsEmpty || payload.Length > MaximumDeliveryFrameBytes)
        {
            error = "Недопустимый размер сообщения RabbitMQ.";
            return false;
        }

        try
        {
            envelope = JsonSerializer.Deserialize<EncryptedEnvelope>(
                payload,
                DeliveryJson.Options);
        }
        catch (JsonException)
        {
            error = "Тело сообщения RabbitMQ не является корректным конвертом.";
            return false;
        }

        if (!IsValidEnvelope(envelope))
        {
            envelope = null;
            error = "Конверт RabbitMQ содержит некорректные обязательные поля.";
            return false;
        }

        return true;
    }

    public static bool TryReadDelivery(
        ReadOnlySpan<byte> payload,
        out EncryptedEnvelope? envelope,
        out string error)
    {
        envelope = null;
        error = string.Empty;
        if (payload.IsEmpty || payload.Length > MaximumDeliveryFrameBytes)
        {
            error = "Недопустимый размер WebSocket-кадра доставки.";
            return false;
        }

        DeliveryFrame? frame;
        try
        {
            frame = JsonSerializer.Deserialize<DeliveryFrame>(
                payload,
                DeliveryJson.Options);
        }
        catch (JsonException)
        {
            error = "WebSocket-кадр доставки не является корректным JSON.";
            return false;
        }

        if (frame is null
            || frame.Type != DeliveryFrameTypes.Delivery
            || frame.Ack is not null
            || frame.Ready is not null
            || frame.Reject is not null
            || !IsValidEnvelope(frame.Delivery))
        {
            error = "WebSocket-кадр не содержит корректный конверт доставки.";
            return false;
        }

        envelope = frame.Delivery;
        return true;
    }

    public static bool TryReadAck(
        ReadOnlySpan<byte> payload,
        out DeliveryAck? ack,
        out string error)
    {
        ack = null;
        if (!TryReadControlFrame(
                payload,
                DeliveryFrameTypes.Ack,
                out DeliveryFrame? frame,
                out error))
        {
            return false;
        }

        if (frame is null
            || frame.Delivery is not null
            || frame.Ready is not null
            || frame.Reject is not null
            || frame.Ack is null
            || !IsValidNotice(
                frame.Ack.RoomId,
                frame.Ack.MessageId,
                frame.Ack.FragmentIndex))
        {
            error = "Ожидалось подтверждение доставленного фрагмента.";
            return false;
        }

        ack = frame.Ack;
        return true;
    }

    public static bool TryReadReady(
        ReadOnlySpan<byte> payload,
        out DeliveryReady? ready,
        out string error)
    {
        ready = null;
        if (!TryReadControlFrame(
                payload,
                DeliveryFrameTypes.Ready,
                out DeliveryFrame? frame,
                out error))
        {
            return false;
        }

        if (frame is null
            || frame.Delivery is not null
            || frame.Ack is not null
            || frame.Reject is not null
            || frame.Ready is null
            || frame.Ready.RoomIds is null)
        {
            error = "Ожидался список комнат, готовых к доставке.";
            return false;
        }

        try
        {
            ValidateReadyRoomIds(frame.Ready.RoomIds);
        }
        catch (ArgumentException)
        {
            error = "Список готовых комнат содержит некорректные идентификаторы.";
            return false;
        }

        ready = frame.Ready;
        return true;
    }

    public static bool TryReadReject(
        ReadOnlySpan<byte> payload,
        out DeliveryReject? rejection,
        out string error)
    {
        rejection = null;
        if (!TryReadControlFrame(
                payload,
                DeliveryFrameTypes.Reject,
                out DeliveryFrame? frame,
                out error))
        {
            return false;
        }

        if (frame is null
            || frame.Delivery is not null
            || frame.Ack is not null
            || frame.Ready is not null
            || frame.Reject is null
            || !IsValidNotice(
                frame.Reject.RoomId,
                frame.Reject.MessageId,
                frame.Reject.FragmentIndex))
        {
            error = "Ожидалось отклонение доставленного фрагмента.";
            return false;
        }

        rejection = frame.Reject;
        return true;
    }

    private static bool TryReadControlFrame(
        ReadOnlySpan<byte> payload,
        string expectedType,
        out DeliveryFrame? frame,
        out string error)
    {
        frame = null;
        error = string.Empty;
        if (payload.IsEmpty || payload.Length > MaximumControlFrameBytes)
        {
            error = "Недопустимый размер служебного WebSocket-кадра.";
            return false;
        }

        try
        {
            frame = JsonSerializer.Deserialize<DeliveryFrame>(
                payload,
                DeliveryJson.Options);
        }
        catch (JsonException)
        {
            error = "Служебный WebSocket-кадр не является корректным JSON.";
            return false;
        }

        if (frame is null || frame.Type != expectedType)
        {
            error = "Неожиданный тип служебного WebSocket-кадра.";
            frame = null;
            return false;
        }

        return true;
    }

    private static void ValidateReadyRoomIds(IReadOnlyCollection<Guid> roomIds)
    {
        if (roomIds.Count > MaximumReadyRoomCount
            || roomIds.Any(roomId => roomId == Guid.Empty)
            || roomIds.Distinct().Count() != roomIds.Count)
        {
            throw new ArgumentException(
                "Список готовых комнат содержит некорректные идентификаторы.",
                nameof(roomIds));
        }
    }

    private static bool IsValidNotice(
        Guid roomId,
        Guid messageId,
        int fragmentIndex)
    {
        return roomId != Guid.Empty
            && messageId != Guid.Empty
            && fragmentIndex >= 0;
    }

    private static void ValidateNotice(
        Guid roomId,
        Guid messageId,
        int fragmentIndex)
    {
        if (!IsValidNotice(roomId, messageId, fragmentIndex))
        {
            throw new ArgumentException(
                "Некорректные идентификаторы служебного кадра.");
        }
    }

    private static bool IsValidEnvelope(EncryptedEnvelope? envelope)
    {
        if (envelope is null
            || envelope.Version != "1"
            || envelope.MessageId == Guid.Empty
            || envelope.RoomId == Guid.Empty
            || envelope.SenderId == Guid.Empty
            || envelope.RecipientId == Guid.Empty
            || !Enum.IsDefined(envelope.Kind)
            || envelope.Ciphertext is null
            || envelope.Ciphertext.Length == 0
            || envelope.InitializationVector is null)
        {
            return false;
        }

        return envelope.Kind switch
        {
            EncryptedPayloadKind.Text =>
                envelope.TransferId is null
                && envelope.FragmentIndex == 0
                && envelope.FragmentCount == 1,
            EncryptedPayloadKind.FileChunk =>
                envelope.TransferId is { } transferId
                && transferId != Guid.Empty
                && envelope.FragmentIndex >= 0
                && envelope.FragmentCount >= 1
                && envelope.FragmentIndex < envelope.FragmentCount,
            _ => false
        };
    }
}
