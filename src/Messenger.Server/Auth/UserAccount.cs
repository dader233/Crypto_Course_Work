namespace Messenger.Server.Auth;

public sealed class UserAccount
{
    private UserAccount()
    {
    }

    public Guid Id { get; private set; }

    public string Login { get; private set; } = string.Empty;

    public byte[] PasswordHash { get; private set; } = [];

    public byte[] PasswordSalt { get; private set; } = [];

    public int PasswordIterations { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public ICollection<UserSession> Sessions { get; private set; } = [];

    public static UserAccount Create(
        string login,
        byte[] passwordHash,
        byte[] passwordSalt,
        int passwordIterations,
        DateTimeOffset createdAtUtc)
    {
        return new UserAccount
        {
            Id = Guid.NewGuid(),
            Login = login,
            PasswordHash = passwordHash,
            PasswordSalt = passwordSalt,
            PasswordIterations = passwordIterations,
            CreatedAtUtc = createdAtUtc
        };
    }
}
