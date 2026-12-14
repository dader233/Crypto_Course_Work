namespace Messenger.Contracts.Delivery;

public static class DeliveryFrameTypes
{
    public const string Delivery = "delivery";
    public const string Ack = "ack";
}

public sealed record DeliveryFrame(
    string Type,
    EncryptedEnvelope? Delivery,
    DeliveryAck? Ack);

public sealed record DeliveryAck(
    Guid RoomId,
    Guid MessageId,
    int FragmentIndex);
