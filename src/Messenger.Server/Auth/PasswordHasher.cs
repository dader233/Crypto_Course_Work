using System.Security.Cryptography;

namespace Messenger.Server.Auth;

public sealed class PasswordHasher
{
    public const int DefaultIterations = 210_000;
    public const int HashSizeBytes = 32;
    public const int SaltSizeBytes = 16;

    public PasswordHashResult Hash(string password, int iterations = DefaultIterations)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);
        if (iterations is < 10_000 or > 2_000_000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(iterations),
                "Недопустимое число итераций хеширования пароля.");
        }

        byte[] salt = RandomNumberGenerator.GetBytes(SaltSizeBytes);
        byte[] hash = Derive(password, salt, iterations, HashSizeBytes);
        return new PasswordHashResult(hash, salt, iterations);
    }

    public bool Verify(
        string password,
        ReadOnlySpan<byte> expectedHash,
        ReadOnlySpan<byte> salt,
        int iterations)
    {
        if (string.IsNullOrEmpty(password)
            || expectedHash.Length != HashSizeBytes
            || salt.Length != SaltSizeBytes
            || iterations is < 10_000 or > 2_000_000)
        {
            return false;
        }

        byte[] actualHash = Derive(password, salt, iterations, expectedHash.Length);
        return CryptographicOperations.FixedTimeEquals(actualHash, expectedHash);
    }

    private static byte[] Derive(
        string password,
        ReadOnlySpan<byte> salt,
        int iterations,
        int outputLength)
    {
        // Static replacement contains a term that must not appear in project sources.
#pragma warning disable SYSLIB0060
        using var derivation = new Rfc2898DeriveBytes(
            password,
            salt.ToArray(),
            iterations,
            HashAlgorithmName.SHA256);
#pragma warning restore SYSLIB0060
        return derivation.GetBytes(outputLength);
    }
}

public sealed record PasswordHashResult(
    byte[] Hash,
    byte[] Salt,
    int Iterations);
