namespace Messenger.Contracts.Delivery;

public static class DeliveryFrameTypes
{
    public const string Delivery = "delivery";
    public const string Ack = "ack";
    public const string Ready = "ready";
    public const string Reject = "reject";
}

public sealed record DeliveryFrame(
    string Type,
    EncryptedEnvelope? Delivery = null,
    DeliveryAck? Ack = null,
    DeliveryReady? Ready = null,
    DeliveryReject? Reject = null);

public sealed record DeliveryAck(
    Guid RoomId,
    Guid MessageId,
    int FragmentIndex);

public sealed record DeliveryReady(
    Guid[] RoomIds);

public sealed record DeliveryReject(
    Guid RoomId,
    Guid MessageId,
    int FragmentIndex);
