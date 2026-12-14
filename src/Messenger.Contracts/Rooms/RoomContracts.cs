namespace Messenger.Contracts.Rooms;

public sealed record CreateRoomRequest(
    Guid PartnerId,
    byte[] CreatorPublicKey,
    RoomAlgorithm Algorithm,
    RoomCipherMode Mode,
    RoomPadding Padding);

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
    DateTimeOffset? ClosedAtUtc);

public enum RoomStatus
{
    Pending,
    Active,
    Closed
}
