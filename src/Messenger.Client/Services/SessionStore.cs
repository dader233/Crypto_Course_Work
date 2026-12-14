using Messenger.Contracts.Auth;

namespace Messenger.Client.Services;

public sealed class SessionStore
{
    public AuthResponse? Current { get; private set; }

    public bool IsAuthenticated =>
        Current is { Token.Length: > 0 } session
        && session.ExpiresAtUtc > DateTimeOffset.UtcNow;

    public void Set(AuthResponse session)
    {
        if (string.IsNullOrWhiteSpace(session.Token)
            || session.User.UserId == Guid.Empty
            || string.IsNullOrWhiteSpace(session.User.Login))
        {
            throw new InvalidOperationException("Нельзя сохранить некорректную сессию.");
        }

        Current = session;
    }

    public void Clear()
    {
        Current = null;
    }
}
