namespace Messenger.Contracts.Delivery;

public sealed record PublishEncryptedChunkRequest(
    Guid MessageId,
    EncryptedPayloadKind Kind,
    Guid? TransferId,
    int FragmentIndex,
    int FragmentCount,
    byte[] InitializationVector,
    byte[]? Delta,
    byte[] Ciphertext);

public sealed record PublishEncryptedChunkResponse(
    Guid MessageId,
    string Status);
