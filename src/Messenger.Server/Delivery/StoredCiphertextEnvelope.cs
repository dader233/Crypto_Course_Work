using Messenger.Contracts.Delivery;

namespace Messenger.Server.Delivery;

public sealed record StoredCiphertextEnvelope(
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
