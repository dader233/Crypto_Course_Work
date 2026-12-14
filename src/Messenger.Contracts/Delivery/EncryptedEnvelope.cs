namespace Messenger.Contracts.Delivery;

public sealed record EncryptedEnvelope(
    string Version,
    Guid MessageId,
    Guid RoomId,
    Guid SenderId,
    Guid RecipientId,
    EncryptedPayloadKind Kind,
    Guid? TransferId,
    int FragmentIndex,
    int FragmentCount,
    byte[] InitializationVector,
    byte[]? Delta,
    byte[] Ciphertext);
