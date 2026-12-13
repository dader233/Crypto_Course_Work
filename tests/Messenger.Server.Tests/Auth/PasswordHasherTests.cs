using Messenger.Server.Auth;

namespace Messenger.Server.Tests.Auth;

public sealed class PasswordHasherTests
{
    private const int TestIterations = 10_000;

    [Fact]
    public void Hash_ProducesSaltedResultWithoutPlaintext()
    {
        var hasher = new PasswordHasher();

        PasswordHashResult result = hasher.Hash("CorrectHorse!", TestIterations);

        Assert.Equal(PasswordHasher.HashSizeBytes, result.Hash.Length);
        Assert.Equal(PasswordHasher.SaltSizeBytes, result.Salt.Length);
        Assert.Equal(TestIterations, result.Iterations);
        Assert.NotEqual(
            "CorrectHorse!"u8.ToArray(),
            result.Hash);
    }

    [Fact]
    public void Hash_UsesFreshSalt()
    {
        var hasher = new PasswordHasher();

        PasswordHashResult first = hasher.Hash("same-password", TestIterations);
        PasswordHashResult second = hasher.Hash("same-password", TestIterations);

        Assert.NotEqual(first.Salt, second.Salt);
        Assert.NotEqual(first.Hash, second.Hash);
    }

    [Fact]
    public void Verify_AcceptsCorrectPasswordAndRejectsWrong()
    {
        var hasher = new PasswordHasher();
        PasswordHashResult result = hasher.Hash("StrongPassword1", TestIterations);

        Assert.True(
            hasher.Verify(
                "StrongPassword1",
                result.Hash,
                result.Salt,
                result.Iterations));
        Assert.False(
            hasher.Verify(
                "StrongPassword2",
                result.Hash,
                result.Salt,
                result.Iterations));
    }

    [Fact]
    public void Verify_RejectsMalformedStoredData()
    {
        var hasher = new PasswordHasher();

        Assert.False(hasher.Verify("Password1", new byte[3], new byte[16], TestIterations));
        Assert.False(hasher.Verify("Password1", new byte[32], new byte[3], TestIterations));
        Assert.False(hasher.Verify("Password1", new byte[32], new byte[16], 0));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(9_999)]
    [InlineData(2_000_001)]
    public void Hash_RejectsUnsupportedIterationCount(int iterations)
    {
        var hasher = new PasswordHasher();

        Assert.Throws<ArgumentOutOfRangeException>(
            () => hasher.Hash("Password1", iterations));
    }
}
