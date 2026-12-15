using System.Security.Cryptography;
using Messenger.Contracts.Delivery;
using Messenger.Contracts.Rooms;
using Messenger.Crypto;

namespace Messenger.Client.Services;

public sealed record EncryptedTextPayload(
    byte[] InitializationVector,
    byte[]? Delta,
    byte[] Ciphertext);

public sealed class SessionKeyUnavailableException(string message)
    : Exception(message);

public sealed class RoomKeyException(string message, Exception innerException)
    : Exception(message, innerException);

public sealed class RoomCryptoService(IMessengerApiClient api) : IDisposable
{
    private readonly object _sync = new();
    private readonly Dictionary<Guid, KeyEntry> _rooms = [];
    private bool _disposed;

    public async Task<RoomResponse> CreateRoomAsync(
        string token,
        Guid partnerId,
        RoomAlgorithm algorithm,
        RoomCipherMode mode,
        RoomPadding padding,
        int keySizeBytes = 16,
        int? rounds = 12,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (keySizeBytes is not (16 or 24 or 32))
        {
            throw new ArgumentOutOfRangeException(
                nameof(keySizeBytes),
                "Размер сеансового ключа должен быть 16, 24 или 32 байта.");
        }

        int? effectiveRounds = algorithm == RoomAlgorithm.Rc5
            ? rounds ?? 12
            : null;
        if (algorithm == RoomAlgorithm.Rc5
            && effectiveRounds is not (>= 1 and <= 255))
        {
            throw new ArgumentOutOfRangeException(
                nameof(rounds),
                "Число раундов RC5 должно быть от 1 до 255.");
        }

        DiffieHellmanParticipant participant =
            DiffieHellmanParticipant.CreateEphemeral();
        bool stored = false;
        try
        {
            RoomResponse response = await api.CreateRoomAsync(
                token,
                new CreateRoomRequest(
                    partnerId,
                    participant.PublicKey.ToArray(),
                    algorithm,
                    mode,
                    padding,
                    keySizeBytes,
                    effectiveRounds),
                cancellationToken);
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_rooms.Remove(response.RoomId, out KeyEntry? old))
                {
                    old.Clear();
                }

                _rooms[response.RoomId] = new KeyEntry(
                    participant,
                    null);
                stored = true;
            }

            return response;
        }
        finally
        {
            if (!stored)
            {
                participant.Dispose();
            }
        }
    }

    public async Task<RoomResponse> JoinRoomAsync(
        string token,
        RoomResponse room,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        KeyEntry entry;
        byte[] publicKey;
        lock (_sync)
        {
            if (!_rooms.TryGetValue(room.RoomId, out KeyEntry? existing)
                || existing.Participant is null)
            {
                if (existing?.SessionKey is not null)
                {
                    return room;
                }

                existing?.Clear();
                entry = new KeyEntry(
                    DiffieHellmanParticipant.CreateEphemeral(),
                    null);
                _rooms[room.RoomId] = entry;
            }
            else
            {
                entry = existing;
            }

            publicKey = entry.Participant!.PublicKey.ToArray();
        }

        RoomResponse response = await api.JoinRoomAsync(
            token,
            room.RoomId,
            new JoinRoomRequest(publicKey),
            cancellationToken);
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
        }

        try
        {
            DeriveKey(
                room.RoomId,
                entry,
                response.CreatorPublicKey,
                response.KeySizeBytes);
        }
        catch (Exception exception) when (exception is CryptographicException or ArgumentException)
        {
            throw new RoomKeyException(
                "Публичный ключ создателя комнаты не прошёл проверку DH.",
                exception);
        }

        return response;
    }

    public bool TrySyncActiveRoom(RoomResponse room)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (room.Status != RoomStatus.Active
            || room.PartnerPublicKey is null)
        {
            return false;
        }

        lock (_sync)
        {
            if (!_rooms.TryGetValue(room.RoomId, out KeyEntry? entry)
                || entry.Participant is null)
            {
                return entry?.SessionKey is not null;
            }

            try
            {
                byte[] key = entry.Participant.AgreeOnSessionKey(
                    room.PartnerPublicKey,
                    room.KeySizeBytes);
                entry.Participant.Dispose();
                entry.Participant = null;
                entry.SessionKey = key;
                return true;
            }
            catch (Exception exception)
                when (exception is CryptographicException or ArgumentException)
            {
                throw new RoomKeyException(
                    "Публичный ключ партнёра не прошёл проверку DH.",
                    exception);
            }
        }
    }

    public bool HasSessionKey(Guid roomId)
    {
        lock (_sync)
        {
            return _rooms.TryGetValue(roomId, out KeyEntry? entry)
                && entry.SessionKey is not null;
        }
    }

    public void RetainActiveSessionKeys(IEnumerable<Guid> activeRoomIds)
    {
        var active = activeRoomIds.ToHashSet();
        lock (_sync)
        {
            foreach ((Guid roomId, KeyEntry entry) in _rooms.ToArray())
            {
                if (entry.SessionKey is not null && !active.Contains(roomId))
                {
                    entry.Clear();
                    _rooms.Remove(roomId);
                }
            }
        }
    }

    public EncryptedTextPayload EncryptText(
        Guid roomId,
        RoomAlgorithm algorithm,
        RoomCipherMode mode,
        RoomPadding padding,
        string text,
        int? rounds = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        ObjectDisposedException.ThrowIf(_disposed, this);
        byte[] plaintext = TextPayloadCodec.Serialize(text);
        try
        {
            lock (_sync)
            {
                byte[] key = GetKeyOrThrow(roomId);
                CipherTransform transform = CreateTransform(
                    algorithm,
                    mode,
                    padding,
                    key,
                    rounds);
                byte[] ciphertext = transform.Encrypt(plaintext);
                return new EncryptedTextPayload(
                    transform.IV.ToArray(),
                    transform.Delta.Length == 0
                        ? null
                        : transform.Delta.ToArray(),
                    ciphertext);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public string DecryptText(
        Guid roomId,
        RoomAlgorithm algorithm,
        RoomCipherMode mode,
        RoomPadding padding,
        ReadOnlySpan<byte> initializationVector,
        ReadOnlySpan<byte> delta,
        ReadOnlySpan<byte> ciphertext,
        int? rounds = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        byte[] plaintext;
        lock (_sync)
        {
            byte[] key = GetKeyOrThrow(roomId);
            IBlockCipher cipher = CreateCipher(algorithm, key, rounds);
            var transform = new CipherTransform(
                cipher,
                MapMode(mode),
                MapPadding(padding),
                initializationVector,
                delta);
            plaintext = transform.Decrypt(ciphertext);
        }

        try
        {
            return TextPayloadCodec.Deserialize(plaintext);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public void RemoveRoomKey(Guid roomId)
    {
        lock (_sync)
        {
            if (_rooms.Remove(roomId, out KeyEntry? entry))
            {
                entry.Clear();
            }
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            foreach (KeyEntry entry in _rooms.Values)
            {
                entry.Clear();
            }

            _rooms.Clear();
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            foreach (KeyEntry entry in _rooms.Values)
            {
                entry.Clear();
            }

            _rooms.Clear();
            _disposed = true;
        }
    }

    private void DeriveKey(
        Guid roomId,
        KeyEntry entry,
        byte[] peerPublicKey,
        int keySizeBytes)
    {
        lock (_sync)
        {
            if (!_rooms.TryGetValue(roomId, out KeyEntry? current)
                || !ReferenceEquals(current, entry)
                || current.Participant is null)
            {
                return;
            }

            byte[] key = current.Participant.AgreeOnSessionKey(
                peerPublicKey,
                keySizeBytes);
            current.Participant.Dispose();
            current.Participant = null;
            current.SessionKey = key;
        }
    }

    private byte[] GetKeyOrThrow(Guid roomId)
    {
        if (_rooms.TryGetValue(roomId, out KeyEntry? entry)
            && entry.SessionKey is not null)
        {
            return entry.SessionKey;
        }

        throw new SessionKeyUnavailableException(
            "Сеансовый ключ комнаты отсутствует. Создайте новую комнату после входа.");
    }

    private static CipherTransform CreateTransform(
        RoomAlgorithm algorithm,
        RoomCipherMode mode,
        RoomPadding padding,
        byte[] key,
        int? rounds)
    {
        IBlockCipher cipher = CreateCipher(algorithm, key, rounds);
        return CipherTransform.CreateWithRandomParameters(
            cipher,
            MapMode(mode),
            MapPadding(padding));
    }

    private static IBlockCipher CreateCipher(
        RoomAlgorithm algorithm,
        byte[] key,
        int? rounds)
    {
        return algorithm switch
        {
            RoomAlgorithm.Rc5 => new Rc5Cipher(key, rounds ?? 12),
            RoomAlgorithm.Magenta => new MagentaCipher(key),
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm))
        };
    }

    private static CipherModeKind MapMode(RoomCipherMode mode)
    {
        return mode switch
        {
            RoomCipherMode.Ecb => CipherModeKind.Ecb,
            RoomCipherMode.Cbc => CipherModeKind.Cbc,
            RoomCipherMode.Pcbc => CipherModeKind.Pcbc,
            RoomCipherMode.Cfb => CipherModeKind.Cfb,
            RoomCipherMode.Ofb => CipherModeKind.Ofb,
            RoomCipherMode.Ctr => CipherModeKind.Ctr,
            RoomCipherMode.RandomDelta => CipherModeKind.RandomDelta,
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
    }

    private static PaddingKind MapPadding(RoomPadding padding)
    {
        return padding switch
        {
            RoomPadding.Zeros => PaddingKind.Zeros,
            RoomPadding.AnsiX923 => PaddingKind.AnsiX923,
            RoomPadding.Pkcs7 => PaddingKind.Pkcs7,
            RoomPadding.Iso10126 => PaddingKind.Iso10126,
            _ => throw new ArgumentOutOfRangeException(nameof(padding))
        };
    }

    private sealed class KeyEntry(
        DiffieHellmanParticipant? participant,
        byte[]? sessionKey)
    {
        public DiffieHellmanParticipant? Participant { get; set; } = participant;

        public byte[]? SessionKey { get; set; } = sessionKey;

        public void Clear()
        {
            Participant?.Dispose();
            Participant = null;
            if (SessionKey is not null)
            {
                CryptographicOperations.ZeroMemory(SessionKey);
                SessionKey = null;
            }
        }
    }
}
