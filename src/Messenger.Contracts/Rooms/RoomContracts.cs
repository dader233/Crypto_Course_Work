namespace Messenger.Contracts.Rooms;

public sealed record CreateRoomRequest(
    Guid PartnerId,
    byte[] CreatorPublicKey,
    RoomAlgorithm Algorithm,
    RoomCipherMode Mode,
    RoomPadding Padding,
    int KeySizeBytes = 16,
    int? Rounds = 12);

public sealed record JoinRoomRequest(byte[] PartnerPublicKey);

public sealed record RoomResponse(
    Guid RoomId,
    Guid CreatorId,
    Guid PartnerId,
    byte[] CreatorPublicKey,
    byte[]? PartnerPublicKey,
    RoomAlgorithm Algorithm,
    RoomCipherMode Mode,
    RoomPadding Padding,
    RoomStatus Status,
    bool CreatorConnected,
    bool PartnerConnected,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? ActivatedAtUtc,
    DateTimeOffset? ClosedAtUtc,
    int KeySizeBytes = 16,
    int? Rounds = 12);

public enum RoomStatus
{
    Pending,
    Active,
    Closed
}
