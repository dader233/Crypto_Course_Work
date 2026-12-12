using System.Numerics;
using System.Security.Cryptography;

namespace Messenger.Crypto;

public sealed class DiffieHellmanParticipant : IDisposable
{
    public const int PrivateExponentSizeBits = 320;
    public const int PrivateExponentSizeBytes = PrivateExponentSizeBits / 8;
    public const int DefaultKeySizeBytes = 16;

    private readonly object _sync = new();
    private readonly byte[] _privateExponent;
    private readonly byte[] _publicKey;
    private bool _disposed;

    private DiffieHellmanParticipant(byte[] privateExponent)
    {
        _privateExponent = privateExponent;
        _publicKey = new byte[DiffieHellmanGroup14.PrimeSizeBytes];

        BigInteger exponent = new(
            privateExponent,
            isUnsigned: true,
            isBigEndian: true);
        BigInteger publicValue = BigInteger.ModPow(
            DiffieHellmanGroup14.Generator,
            exponent,
            DiffieHellmanGroup14.Prime);
        WriteUnsignedFixed(publicValue, _publicKey);
    }

    public ReadOnlySpan<byte> PublicKey
    {
        get
        {
            lock (_sync)
            {
                EnsureNotDisposed();
                return _publicKey;
            }
        }
    }

    public static DiffieHellmanParticipant CreateEphemeral()
    {
        byte[] privateExponent = RandomNumberGenerator.GetBytes(
            PrivateExponentSizeBytes);
        privateExponent[0] |= 0x80;
        return new DiffieHellmanParticipant(privateExponent);
    }

    internal static DiffieHellmanParticipant CreateForTesting(
        ReadOnlySpan<byte> privateExponent)
    {
        if (privateExponent.IsEmpty)
        {
            throw new ArgumentException("Приватный показатель не может быть пустым.");
        }

        BigInteger exponent = new(
            privateExponent,
            isUnsigned: true,
            isBigEndian: true);
        if (exponent <= BigInteger.One
            || exponent >= DiffieHellmanGroup14.SubgroupOrder - BigInteger.One)
        {
            throw new ArgumentOutOfRangeException(
                nameof(privateExponent),
                "Приватный показатель вне допустимого диапазона.");
        }

        return new DiffieHellmanParticipant(privateExponent.ToArray());
    }

    public byte[] AgreeOnSessionKey(
        ReadOnlySpan<byte> peerPublicKey,
        int keyLengthBytes = DefaultKeySizeBytes)
    {
        if (keyLengthBytes is not (16 or 24 or 32))
        {
            throw new ArgumentOutOfRangeException(
                nameof(keyLengthBytes),
                "Длина сеансового ключа должна быть 16, 24 или 32 байта.");
        }

        BigInteger peerPublicValue = ParseAndValidatePeerPublicKey(peerPublicKey);
        lock (_sync)
        {
            EnsureNotDisposed();

            BigInteger exponent = new(
                _privateExponent,
                isUnsigned: true,
                isBigEndian: true);
            BigInteger sharedSecretValue = BigInteger.ModPow(
                peerPublicValue,
                exponent,
                DiffieHellmanGroup14.Prime);
            Span<byte> sharedSecret = stackalloc byte[DiffieHellmanGroup14.PrimeSizeBytes];

            try
            {
                WriteUnsignedFixed(sharedSecretValue, sharedSecret);
                return sharedSecret[^keyLengthBytes..].ToArray();
            }
            finally
            {
                CryptographicOperations.ZeroMemory(sharedSecret);
            }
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

            CryptographicOperations.ZeroMemory(_privateExponent);
            _disposed = true;
        }
    }

    private static BigInteger ParseAndValidatePeerPublicKey(ReadOnlySpan<byte> peerPublicKey)
    {
        if (peerPublicKey.Length != DiffieHellmanGroup14.PrimeSizeBytes)
        {
            throw new ArgumentException(
                "Публичное значение DH должно содержать 256 байтов.",
                nameof(peerPublicKey));
        }

        BigInteger value = new(
            peerPublicKey,
            isUnsigned: true,
            isBigEndian: true);

        if (value <= BigInteger.One
            || value >= DiffieHellmanGroup14.Prime - BigInteger.One)
        {
            throw new CryptographicException("Недопустимое публичное значение DH.");
        }

        if (BigInteger.ModPow(
                value,
                DiffieHellmanGroup14.SubgroupOrder,
                DiffieHellmanGroup14.Prime) != BigInteger.One)
        {
            throw new CryptographicException(
                "Публичное значение DH не принадлежит требуемой подгруппе.");
        }

        return value;
    }

    private static void WriteUnsignedFixed(BigInteger value, Span<byte> destination)
    {
        destination.Clear();
        if (!value.TryWriteBytes(destination, out int bytesWritten, isUnsigned: true, isBigEndian: true))
        {
            throw new CryptographicException(
                "Значение DH не помещается в фиксированную длину.");
        }

        if (bytesWritten < destination.Length)
        {
            destination[..bytesWritten].CopyTo(destination[^bytesWritten..]);
            destination[..^bytesWritten].Clear();
        }
    }

    private void EnsureNotDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(DiffieHellmanParticipant));
        }
    }
}
