using Messenger.Server.Auth;

namespace Messenger.Server.Tests.Auth;

public sealed class SessionTokensTests
{
    [Fact]
    public void Issue_CreatesRandomHexTokenAndHash()
    {
        IssuedSessionToken first = SessionTokens.Issue();
        IssuedSessionToken second = SessionTokens.Issue();

        Assert.Equal(SessionTokens.TokenLength, first.Value.Length);
        Assert.Equal(SessionTokens.HashLength, first.Hash.Length);
        Assert.True(SessionTokens.IsValidFormat(first.Value));
        Assert.NotEqual(first.Value, second.Value);
        Assert.NotEqual(first.Hash, second.Hash);
        Assert.NotEqual(first.Value, first.Hash);
    }

    [Fact]
    public void Hash_IsDeterministicAndDoesNotContainRawToken()
    {
        IssuedSessionToken issued = SessionTokens.Issue();

        string first = SessionTokens.Hash(issued.Value);
        string second = SessionTokens.Hash(issued.Value);

        Assert.Equal(first, second);
        Assert.Equal(issued.Hash, first);
        Assert.DoesNotContain(issued.Value, first, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("short")]
    [InlineData("zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")]
    public void IsValidFormat_RejectsMalformedToken(string? token)
    {
        Assert.False(SessionTokens.IsValidFormat(token));
    }
}
