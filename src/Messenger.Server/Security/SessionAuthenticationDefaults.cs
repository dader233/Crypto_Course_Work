namespace Messenger.Server.Security;

public static class SessionAuthenticationDefaults
{
    public const string Scheme = "SessionToken";
    public const string SessionIdClaim = "session_id";
    public const string ExpiresAtUtcClaim = "session_expires_at";
}
