using System.Security.Cryptography;
using System.Text;

namespace Messenger.Server.Auth;

public static class SessionTokens
{
    public const int TokenSizeBytes = 32;
    public const int TokenLength = 2 * TokenSizeBytes;
    public const int HashLength = 2 * TokenSizeBytes;
    public const int DefaultLifetimeHours = 8;

    public static IssuedSessionToken Issue()
    {
        string token = Convert.ToHexString(
            RandomNumberGenerator.GetBytes(TokenSizeBytes));
        return new IssuedSessionToken(token, Hash(token));
    }

    public static string Hash(string token)
    {
        if (!IsValidFormat(token))
        {
            throw new ArgumentException("Некорректный формат токена сессии.", nameof(token));
        }

        byte[] hash = SHA256.HashData(Encoding.ASCII.GetBytes(token));
        return Convert.ToHexString(hash);
    }

    public static bool IsValidFormat(string? token)
    {
        return token is { Length: TokenLength }
            && token.All(char.IsAsciiHexDigit);
    }
}

public sealed record IssuedSessionToken(string Value, string Hash);
