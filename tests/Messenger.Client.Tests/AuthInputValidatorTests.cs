using Messenger.Client.Validation;

namespace Messenger.Client.Tests;

public sealed class AuthInputValidatorTests
{
    [Theory]
    [InlineData("")]
    [InlineData("ab")]
    [InlineData("has space")]
    [InlineData("Кириллица")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public void TryNormalizeLogin_RejectsInvalidValue(string value)
    {
        Assert.False(AuthInputValidator.TryNormalizeLogin(
            value,
            out _,
            out _));
    }

    [Fact]
    public void TryNormalizeLogin_TrimsAndLowercases()
    {
        bool valid = AuthInputValidator.TryNormalizeLogin(
            "  Alice.User-1  ",
            out string login,
            out _);

        Assert.True(valid);
        Assert.Equal("alice.user-1", login);
    }

    [Theory]
    [InlineData("")]
    [InlineData("short")]
    [InlineData("1234567")]
    public void TryValidateLoginForm_RejectsInvalidPassword(string password)
    {
        Assert.False(AuthInputValidator.TryValidateLoginForm(
            "alice",
            password,
            out _,
            out _));
    }

    [Fact]
    public void TryValidateLoginForm_AcceptsValidCredentials()
    {
        Assert.True(AuthInputValidator.TryValidateLoginForm(
            " Alice ",
            "StrongPassword1",
            out string login,
            out _));
        Assert.Equal("alice", login);
    }

    [Fact]
    public void TryValidateRegistration_RejectsMismatchAndShortPassword()
    {
        Assert.False(AuthInputValidator.TryValidateRegistration(
            "alice",
            "StrongPassword1",
            "DifferentPassword1",
            out _,
            out string mismatch));
        Assert.Equal("Пароли не совпадают.", mismatch);
        Assert.False(AuthInputValidator.TryValidateRegistration(
            "alice",
            "short",
            "short",
            out _,
            out _));
    }

    [Fact]
    public void TryValidateRegistration_AcceptsValidInput()
    {
        Assert.True(AuthInputValidator.TryValidateRegistration(
            " Alice ",
            "StrongPassword1",
            "StrongPassword1",
            out string login,
            out _));
        Assert.Equal("alice", login);
    }
}
