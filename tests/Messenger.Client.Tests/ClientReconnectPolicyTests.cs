using Messenger.Client.Services;

namespace Messenger.Client.Tests;

public sealed class ClientReconnectPolicyTests
{
    [Fact]
    public void CalculateDelay_UsesExponentialBackoffWithCap()
    {
        Assert.Equal(
            TimeSpan.FromMilliseconds(250),
            ClientReconnectPolicy.CalculateDelay(1));
        Assert.Equal(
            TimeSpan.FromMilliseconds(500),
            ClientReconnectPolicy.CalculateDelay(2));
        Assert.Equal(
            TimeSpan.FromMilliseconds(1000),
            ClientReconnectPolicy.CalculateDelay(3));
        Assert.Equal(
            TimeSpan.FromMilliseconds(5000),
            ClientReconnectPolicy.CalculateDelay(20));
    }
}
