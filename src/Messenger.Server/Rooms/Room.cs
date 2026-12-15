using Messenger.Contracts.Rooms;

namespace Messenger.Server.Rooms;

public sealed class Room
{
    public const int PublicKeySizeBytes = 256;

    private Room()
    {
    }

    public Guid Id { get; private set; }

    public Guid CreatorId { get; private set; }

    public Guid PartnerId { get; private set; }

    public byte[] CreatorPublicKey { get; private set; } = [];

    public byte[]? PartnerPublicKey { get; private set; }

    public RoomAlgorithm Algorithm { get; private set; }

    public RoomCipherMode Mode { get; private set; }

    public RoomPadding Padding { get; private set; }

    public int KeySizeBytes { get; private set; }

    public int? Rounds { get; private set; }

    public RoomStatus Status { get; private set; }

    public bool CreatorConnected { get; private set; }

    public bool PartnerConnected { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset? ActivatedAtUtc { get; private set; }

    public DateTimeOffset? ClosedAtUtc { get; private set; }

    public static Room Create(
        Guid creatorId,
        Guid partnerId,
        ReadOnlySpan<byte> creatorPublicKey,
        RoomAlgorithm algorithm,
        RoomCipherMode mode,
        RoomPadding padding,
        DateTimeOffset createdAtUtc,
        int keySizeBytes = 16,
        int? rounds = null)
    {
        if (creatorId == Guid.Empty
            || partnerId == Guid.Empty
            || creatorId == partnerId)
        {
            throw new ArgumentException("Нужны два разных ненулевых пользователя.");
        }

        ValidatePublicKey(creatorPublicKey);
        ValidateParameters(algorithm, mode, padding);
        int? effectiveRounds = algorithm == RoomAlgorithm.Rc5 && rounds is null
            ? 12
            : rounds;
        ValidateCryptoParameters(algorithm, keySizeBytes, effectiveRounds);

        return new Room
        {
            Id = Guid.NewGuid(),
            CreatorId = creatorId,
            PartnerId = partnerId,
            CreatorPublicKey = creatorPublicKey.ToArray(),
            Algorithm = algorithm,
            Mode = mode,
            Padding = padding,
            KeySizeBytes = keySizeBytes,
            Rounds = effectiveRounds,
            Status = RoomStatus.Pending,
            CreatorConnected = true,
            CreatedAtUtc = createdAtUtc
        };
    }

    public bool IsParticipant(Guid userId)
    {
        return CreatorId == userId || PartnerId == userId;
    }

    public bool Join(Guid userId, ReadOnlySpan<byte> partnerPublicKey, DateTimeOffset now)
    {
        if (userId != PartnerId || Status == RoomStatus.Closed)
        {
            return false;
        }

        ValidatePublicKey(partnerPublicKey);
        if (PartnerPublicKey is not null)
        {
            if (!PartnerPublicKey.AsSpan().SequenceEqual(partnerPublicKey))
            {
                throw new InvalidOperationException(
                    "Публичный ключ партнёра уже зафиксирован.");
            }

            return true;
        }

        PartnerPublicKey = partnerPublicKey.ToArray();
        PartnerConnected = true;
        ActivatedAtUtc = now;
        Status = RoomStatus.Active;
        return true;
    }

    public void SetConnected(Guid userId, bool connected)
    {
        if (Status != RoomStatus.Active || !IsParticipant(userId))
        {
            throw new InvalidOperationException("Комната недоступна для подключения.");
        }

        if (userId == CreatorId)
        {
            CreatorConnected = connected;
        }
        else
        {
            PartnerConnected = connected;
        }
    }

    public void Close(Guid userId, DateTimeOffset now)
    {
        if (userId != CreatorId)
        {
            throw new UnauthorizedAccessException("Закрыть комнату может только создатель.");
        }

        if (Status == RoomStatus.Closed)
        {
            return;
        }

        Status = RoomStatus.Closed;
        CreatorConnected = false;
        PartnerConnected = false;
        ClosedAtUtc = now;
    }

    public static void ValidatePublicKey(ReadOnlySpan<byte> publicKey)
    {
        if (publicKey.Length != PublicKeySizeBytes
            || publicKey.IndexOfAnyExcept((byte)0) < 0)
        {
            throw new ArgumentException(
                "Публичный ключ DH должен содержать 256 байтов и быть не нулевым.");
        }
    }

    private static void ValidateParameters(
        RoomAlgorithm algorithm,
        RoomCipherMode mode,
        RoomPadding padding)
    {
        if (!Enum.IsDefined(algorithm)
            || !Enum.IsDefined(mode)
            || !Enum.IsDefined(padding))
        {
            throw new ArgumentOutOfRangeException(
                "Параметры шифрования комнаты не поддерживаются.");
        }
    }

    public static bool AreValidCryptoParameters(
        RoomAlgorithm algorithm,
        int keySizeBytes,
        int? rounds)
    {
        if (keySizeBytes is not (16 or 24 or 32))
        {
            return false;
        }

        return algorithm switch
        {
            RoomAlgorithm.Rc5 => rounds is >= 1 and <= 255,
            RoomAlgorithm.Magenta => rounds is null,
            _ => false
        };
    }

    private static void ValidateCryptoParameters(
        RoomAlgorithm algorithm,
        int keySizeBytes,
        int? rounds)
    {
        if (!AreValidCryptoParameters(algorithm, keySizeBytes, rounds))
        {
            throw new ArgumentOutOfRangeException(
                nameof(keySizeBytes),
                "Параметры ключа или раундов не поддерживаются выбранным алгоритмом.");
        }
    }
}
