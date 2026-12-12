namespace Messenger.Crypto.Tests;

public sealed class MagentaKeyScheduleTests
{
    [Fact]
    public void Constructor_ConstantsMatchSpecification()
    {
        Assert.Equal(8, MagentaKeySchedule.SubkeySizeBytes);
        Assert.Equal(16, MagentaKeySchedule.DefaultKeySizeBytes);
        Assert.Equal(6, MagentaKeySchedule.Rounds128Key);
        Assert.Equal(6, MagentaKeySchedule.Rounds192Key);
        Assert.Equal(8, MagentaKeySchedule.Rounds256Key);
    }

    [Fact]
    public void Constructor_128BitKey_SplitsIntoTwoSubkeys()
    {
        var schedule = new MagentaKeySchedule(CreateKey(16));

        Assert.Equal(16, schedule.KeySizeBytes);
        Assert.Equal(2, schedule.SubkeyCount);
        Assert.Equal(6, schedule.RoundCount);
        Assert.Equal([0, 1, 2, 3, 4, 5, 6, 7], schedule.GetSubkey(0).ToArray());
        Assert.Equal([8, 9, 10, 11, 12, 13, 14, 15], schedule.GetSubkey(1).ToArray());
    }

    [Fact]
    public void RoundKeys_128BitKey_ArePalindromic()
    {
        var schedule = new MagentaKeySchedule(CreateKey(16));

        AssertRoundKeyOrder(schedule, [0, 0, 1, 1, 0, 0]);
    }

    [Fact]
    public void Constructor_192BitKey_SplitsIntoThreeSubkeys()
    {
        var schedule = new MagentaKeySchedule(CreateKey(24));

        Assert.Equal(24, schedule.KeySizeBytes);
        Assert.Equal(3, schedule.SubkeyCount);
        Assert.Equal(6, schedule.RoundCount);
        Assert.Equal([0, 1, 2, 3, 4, 5, 6, 7], schedule.GetSubkey(0).ToArray());
        Assert.Equal([8, 9, 10, 11, 12, 13, 14, 15], schedule.GetSubkey(1).ToArray());
        Assert.Equal([16, 17, 18, 19, 20, 21, 22, 23], schedule.GetSubkey(2).ToArray());
    }

    [Fact]
    public void RoundKeys_192BitKey_ArePalindromic()
    {
        var schedule = new MagentaKeySchedule(CreateKey(24));

        AssertRoundKeyOrder(schedule, [0, 1, 2, 2, 1, 0]);
    }

    [Fact]
    public void Constructor_256BitKey_SplitsIntoFourSubkeys()
    {
        var schedule = new MagentaKeySchedule(CreateKey(32));

        Assert.Equal(32, schedule.KeySizeBytes);
        Assert.Equal(4, schedule.SubkeyCount);
        Assert.Equal(8, schedule.RoundCount);
        Assert.Equal([0, 1, 2, 3, 4, 5, 6, 7], schedule.GetSubkey(0).ToArray());
        Assert.Equal([8, 9, 10, 11, 12, 13, 14, 15], schedule.GetSubkey(1).ToArray());
        Assert.Equal([16, 17, 18, 19, 20, 21, 22, 23], schedule.GetSubkey(2).ToArray());
        Assert.Equal([24, 25, 26, 27, 28, 29, 30, 31], schedule.GetSubkey(3).ToArray());
    }

    [Fact]
    public void RoundKeys_256BitKey_ArePalindromic()
    {
        var schedule = new MagentaKeySchedule(CreateKey(32));

        AssertRoundKeyOrder(schedule, [0, 1, 2, 3, 3, 2, 1, 0]);
    }

    [Fact]
    public void Constructor_CopiesKeyBytes()
    {
        byte[] key = CreateKey(16);
        var schedule = new MagentaKeySchedule(key);

        key[0] = 0xFF;
        key[8] = 0xEE;

        Assert.Equal(0, schedule.GetSubkey(0)[0]);
        Assert.Equal(8, schedule.GetSubkey(1)[0]);
    }

    [Fact]
    public void Constructor_DoesNotModifyKey()
    {
        byte[] key = CreateKey(32);
        byte[] original = key[..];

        _ = new MagentaKeySchedule(key);

        Assert.Equal(original, key);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(15)]
    [InlineData(17)]
    [InlineData(23)]
    [InlineData(25)]
    [InlineData(31)]
    [InlineData(33)]
    [InlineData(255)]
    public void Constructor_RejectsUnsupportedKeyLength(int keyLength)
    {
        Assert.Throws<ArgumentException>(
            () => new MagentaKeySchedule(new byte[keyLength]));
    }

    private static void AssertRoundKeyOrder(MagentaKeySchedule schedule, int[] expectedIndexes)
    {
        Assert.Equal(expectedIndexes.Length, schedule.RoundCount);

        for (int round = 0; round < expectedIndexes.Length; round++)
        {
            Assert.Equal(
                schedule.GetSubkey(expectedIndexes[round]).ToArray(),
                schedule.GetRoundKey(round).ToArray());
        }
    }

    private static byte[] CreateKey(int length)
    {
        return Enumerable.Range(0, length).Select(value => (byte)value).ToArray();
    }
}
