namespace Messenger.Server.Auth;

public static class LoginRules
{
    public const int MinimumLength = 3;
    public const int MaximumLength = 32;

    public static bool TryNormalize(string? value, out string login)
    {
        login = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        string candidate = value.Trim().ToLowerInvariant();
        if (candidate.Length is < MinimumLength or > MaximumLength)
        {
            return false;
        }

        if (!candidate.All(IsAllowedCharacter))
        {
            return false;
        }

        login = candidate;
        return true;
    }

    private static bool IsAllowedCharacter(char value)
    {
        return char.IsAsciiLetterOrDigit(value) || value is '_' or '-' or '.';
    }
}
