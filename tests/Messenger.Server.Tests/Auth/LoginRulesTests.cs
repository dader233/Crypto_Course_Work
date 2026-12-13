using Messenger.Server.Auth;

namespace Messenger.Server.Tests.Auth;

public sealed class LoginRulesTests
{
    [Theory]
    [InlineData(" Student_One ", "student_one")]
    [InlineData("user.name", "user.name")]
    [InlineData("user-name", "user-name")]
    [InlineData("AbC123", "abc123")]
    public void TryNormalize_AcceptsValidLogin(string input, string expected)
    {
        bool success = LoginRules.TryNormalize(input, out string login);

        Assert.True(success);
        Assert.Equal(expected, login);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ab")]
    [InlineData("логин")]
    [InlineData("user name")]
    [InlineData("user@example.com")]
    public void TryNormalize_RejectsInvalidLogin(string? input)
    {
        bool success = LoginRules.TryNormalize(input, out _);

        Assert.False(success);
    }

    [Fact]
    public void TryNormalize_RejectsLoginLongerThanMaximum()
    {
        string login = new('a', LoginRules.MaximumLength + 1);

        Assert.False(LoginRules.TryNormalize(login, out _));
    }
}
