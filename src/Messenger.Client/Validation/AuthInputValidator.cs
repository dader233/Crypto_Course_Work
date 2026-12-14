namespace Messenger.Client.Validation;

public static class AuthInputValidator
{
    public const int LoginMinimumLength = 3;
    public const int LoginMaximumLength = 32;
    public const int PasswordMinimumLength = 8;
    public const int PasswordMaximumLength = 128;

    public static bool TryNormalizeLogin(
        string? value,
        out string login,
        out string error)
    {
        login = string.Empty;
        error = string.Empty;
        string candidate = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (candidate.Length is < LoginMinimumLength or > LoginMaximumLength
            || !candidate.All(IsAllowedLoginCharacter))
        {
            error =
                $"Логин должен содержать {LoginMinimumLength}–{LoginMaximumLength} латинских букв, цифр, точек, дефисов или подчёркиваний.";
            return false;
        }

        login = candidate;
        return true;
    }

    public static bool TryValidateRegistration(
        string? loginValue,
        string? password,
        string? passwordConfirmation,
        out string login,
        out string error)
    {
        if (!TryNormalizeLogin(loginValue, out login, out error))
        {
            return false;
        }

        if (!IsValidPassword(password))
        {
            error = PasswordError();
            return false;
        }

        if (!string.Equals(password, passwordConfirmation, StringComparison.Ordinal))
        {
            error = "Пароли не совпадают.";
            return false;
        }

        return true;
    }

    public static bool TryValidateLoginForm(
        string? loginValue,
        string? password,
        out string login,
        out string error)
    {
        if (!TryNormalizeLogin(loginValue, out login, out error))
        {
            return false;
        }

        if (!IsValidPassword(password))
        {
            error = PasswordError();
            return false;
        }

        return true;
    }

    private static bool IsValidPassword(string? password)
    {
        return !string.IsNullOrEmpty(password)
            && password.Length is >= PasswordMinimumLength and <= PasswordMaximumLength;
    }

    private static bool IsAllowedLoginCharacter(char value)
    {
        return char.IsAsciiLetterOrDigit(value) || value is '_' or '-' or '.';
    }

    private static string PasswordError()
    {
        return $"Пароль должен содержать от {PasswordMinimumLength} до {PasswordMaximumLength} символов.";
    }
}
