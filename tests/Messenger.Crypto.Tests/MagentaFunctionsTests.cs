namespace Messenger.Crypto.Tests;

public sealed class MagentaFunctionsTests
{
    [Fact]
    public void F_IsPermutationAndMatchesSpecification()
    {
        byte[] values = MagentaFunctions.F.ToArray();

        Assert.Equal(
            [1, 2, 4, 8, 16, 32, 64, 128, 101, 202, 241, 135, 107, 214, 201, 247],
            values[..16]);
        Assert.Equal(178, values[254]);
        Assert.Equal(0, values[255]);
        Assert.Equal(256, values.Distinct().Count());
    }

    [Fact]
    public void PE_MatchesDefinition()
    {
        Span<byte> output = stackalloc byte[2];

        MagentaFunctions.PE(0, 1, output);

        Assert.Equal([4, 1], output.ToArray());
    }

    [Fact]
    public void Permute_MatchesKnownResult()
    {
        byte[] input = Enumerable.Range(0, 16).Select(value => (byte)value).ToArray();
        Span<byte> output = stackalloc byte[16];

        MagentaFunctions.Permute(input, output);

        Assert.Equal(
            Convert.FromHexString("FFCAC68776C96C080DE3054B1632E5E7"),
            output.ToArray());
    }

    [Fact]
    public void ApplyT_MatchesKnownResult()
    {
        byte[] input = Enumerable.Range(0, 16).Select(value => (byte)value).ToArray();
        Span<byte> output = stackalloc byte[16];

        MagentaFunctions.ApplyT(input, output);

        Assert.Equal(
            Convert.FromHexString("1FACD99192C452795564AAF57D0FC5B9"),
            output.ToArray());
    }

    [Fact]
    public void Shuffle_PlacesEvenBytesBeforeOddBytes()
    {
        byte[] input = Enumerable.Range(0, 16).Select(value => (byte)value).ToArray();
        Span<byte> output = stackalloc byte[16];

        MagentaFunctions.Shuffle(input, output);

        Assert.Equal(
            Convert.FromHexString("00020406080A0C0E01030507090B0D0F"),
            output.ToArray());
    }

    [Fact]
    public void ApplyC_MatchesKnownResultsForOneTwoAndThreeRounds()
    {
        byte[] input = Enumerable.Range(0, 16).Select(value => (byte)value).ToArray();
        Span<byte> output = stackalloc byte[16];

        MagentaFunctions.ApplyC(1, input, output);
        Assert.Equal(
            Convert.FromHexString("1FACD99192C452795564AAF57D0FC5B9"),
            output.ToArray());

        MagentaFunctions.ApplyC(2, input, output);
        Assert.Equal(
            Convert.FromHexString("4E086FDED1282687FE01BEE939D7E92E"),
            output.ToArray());

        MagentaFunctions.ApplyC(3, input, output);
        Assert.Equal(
            Convert.FromHexString("DE5236170434BBB6B3BEEF744FF5CFAC"),
            output.ToArray());
    }

    [Fact]
    public void E3_ReturnsEvenBytesOfThirdRound()
    {
        byte[] input = Enumerable.Range(0, 16).Select(value => (byte)value).ToArray();
        Span<byte> output = stackalloc byte[8];

        MagentaFunctions.E3(input, output);

        Assert.Equal(Convert.FromHexString("DE3604BBB3EF4FCF"), output.ToArray());
    }

    [Fact]
    public void ApplyC_RejectsNonPositiveRounds()
    {
        byte[] input = new byte[16];
        byte[] output = new byte[16];

        Assert.Throws<ArgumentOutOfRangeException>(
            () => MagentaFunctions.ApplyC(0, input, output));
    }
}
