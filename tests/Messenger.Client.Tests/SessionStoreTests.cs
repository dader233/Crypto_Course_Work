using Messenger.Client.Services;
using Messenger.Contracts.Auth;

namespace Messenger.Client.Tests;

public sealed class SessionStoreTests
{
    [Fact]
    public void SetAndClear_ChangeAuthenticationState()
    {
        var store = new SessionStore();
        store.Set(new AuthResponse(
            "token",
            DateTimeOffset.UtcNow.AddHours(8),
            new AuthUserResponse(Guid.NewGuid(), "alice")));

        Assert.True(store.IsAuthenticated);

        store.Clear();

        Assert.False(store.IsAuthenticated);
        Assert.Null(store.Current);
    }

    [Fact]
    public void ExpiredSession_IsNotAuthenticated()
    {
        var store = new SessionStore();
        store.Set(new AuthResponse(
            "token",
            DateTimeOffset.UtcNow.AddSeconds(-1),
            new AuthUserResponse(Guid.NewGuid(), "alice")));

        Assert.False(store.IsAuthenticated);
    }

    [Fact]
    public void Set_RejectsIncompleteSession()
    {
        var store = new SessionStore();

        Assert.Throws<InvalidOperationException>(() => store.Set(
            new AuthResponse(
                string.Empty,
                DateTimeOffset.UtcNow.AddHours(1),
                new AuthUserResponse(Guid.NewGuid(), "alice"))));
    }
}
