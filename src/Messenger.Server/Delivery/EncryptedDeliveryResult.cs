namespace Messenger.Server.Delivery;

public enum EncryptedDeliveryResultStatus
{
    Success,
    InvalidInput,
    NotFound,
    Forbidden,
    Conflict,
    Unavailable
}

public sealed record EncryptedDeliveryResult<T>(
    EncryptedDeliveryResultStatus Status,
    T? Value,
    string? Error = null);
