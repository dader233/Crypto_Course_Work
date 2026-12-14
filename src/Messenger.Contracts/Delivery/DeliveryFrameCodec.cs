using System.Text.Json;

namespace Messenger.Contracts.Delivery;

public static class DeliveryFrameCodec
{
    public const int MaximumAckFrameBytes = 16 * 1024;
    public const int MaximumDeliveryFrameBytes = 2 * 1024 * 1024;

    public static byte[] SerializeDelivery(EncryptedEnvelope envelope)
    {
        return JsonSerializer.SerializeToUtf8Bytes(
            new DeliveryFrame(DeliveryFrameTypes.Delivery, envelope, null),
            DeliveryJson.Options);
    }

    public static byte[] SerializeAck(DeliveryAck ack)
    {
        return JsonSerializer.SerializeToUtf8Bytes(
            new DeliveryFrame(DeliveryFrameTypes.Ack, null, ack),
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
            envelope = null;
            error = "Конверт RabbitMQ содержит некорректные обязательные поля.";
            return false;
        }

        return true;
    }

    public static bool TryReadAck(
        ReadOnlySpan<byte> payload,
        out DeliveryAck? ack,
        out string error)
    {
        ack = null;
        error = string.Empty;
        if (payload.IsEmpty || payload.Length > MaximumAckFrameBytes)
        {
            error = "Недопустимый размер WebSocket-кадра подтверждения.";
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
            error = "WebSocket-кадр не является корректным JSON.";
            return false;
        }

        if (frame is null
            || frame.Type != DeliveryFrameTypes.Ack
            || frame.Delivery is not null
            || frame.Ack is null
            || frame.Ack.RoomId == Guid.Empty
            || frame.Ack.MessageId == Guid.Empty
            || frame.Ack.FragmentIndex < 0)
        {
            error = "Ожидалось подтверждение доставленного фрагмента.";
            return false;
        }

        ack = frame.Ack;
        return true;
    }
}
