using Messenger.Contracts.Rooms;

namespace Messenger.Server.Rooms;

public enum RoomResultStatus
{
    Success,
    InvalidInput,
    NotFound,
    Conflict,
    Forbidden,
    Unavailable
}

public sealed record RoomResult<T>(
    RoomResultStatus Status,
    T? Value,
    string? Error = null);
