namespace Messenger.Crypto.Tests;

public sealed class Rc5KeyScheduleTests
{
    private static readonly uint[] ZeroKeySubkeys =
    [
        0x9BBBD8C8, 0x1A37F7FB, 0x46F8E8C5, 0x460C6085,
        0x70F83B8A, 0x284B8303, 0x513E1454, 0xF621ED22,
        0x3125065D, 0x11A83A5D, 0xD427686B, 0x713AD82D,
        0x4B792F99, 0x2799A4DD, 0xA7901C49, 0xDEDE871A,
        0x36C03196, 0xA7EFC249, 0x61A78BB8, 0x3B0A1D2B,
        0x4DBFCA76, 0xAE162167, 0x30D76B0A, 0x43192304,
        0xF6CC1431, 0x65046380
    ];

    private static readonly uint[] SequentialKeySubkeys =
    [
        0xD447E233, 0xD82EEC20, 0x84FCE219, 0xB93353DE,
        0x5AC2588F, 0x48E922F1, 0x879F5460, 0x1A693A4B,
        0x5171B55F, 0x9A206E4D, 0x9966C4A0, 0xB166B0D7,
        0x89CC6827, 0xCBE1B9B7, 0x1BB7F44F, 0x638829B4,
        0x4DA0AB3A, 0x74E54561, 0x5EB4DEE9, 0xBEF10188,
        0x728A511F, 0x37A8DEBC, 0x5735676A, 0xF96B764A,
        0x7AEC5407, 0x15E8E206
    ];

    private static readonly uint[] SingleByteKeySubkeys =
    [
        0x8F10367D, 0xBC9233EB, 0x6F042344, 0xAEBF2D59,
        0x5A128276, 0x29125282, 0x3959541C, 0x63D945D2,
        0xC26448FF, 0x1341D5A2, 0x985A255C, 0xFB4F905D,
        0x0C95AAED, 0xB203CFC5, 0xC4419147, 0xCAB3E65F,
        0x68F60E6E, 0x0D0BFF47, 0xE1E29B1A, 0xCF7804B2,
        0x4DEF0FE6, 0x0CEA66F7, 0x88DF347C, 0x337E5BA9,
        0x20AB5E22, 0x6EC7FD49
    ];

    [Fact]
    public void Constructor_DefaultProfile_HasNominalParameters()
    {
        var schedule = new Rc5KeySchedule(new byte[16]);

        Assert.Equal(12, schedule.Rounds);
        Assert.Equal(16, schedule.KeySizeBytes);
        Assert.Equal(26, schedule.SubkeyCount);
        Assert.Equal(32, Rc5KeySchedule.WordSizeBits);
        Assert.Equal(4, Rc5KeySchedule.WordSizeBytes);
        Assert.Equal(0xB7E15163, Rc5KeySchedule.P32);
        Assert.Equal(0x9E3779B9, Rc5KeySchedule.Q32);
    }

    [Fact]
    public void Expand_ZeroKey_MatchesKnownSubkeys()
    {
        var schedule = new Rc5KeySchedule(new byte[16]);

        Assert.Equal(ZeroKeySubkeys, ReadSubkeys(schedule));
    }

    [Fact]
    public void Expand_SequentialKey_MatchesKnownSubkeys()
    {
        byte[] key = Enumerable.Range(0, 16).Select(value => (byte)value).ToArray();

        var schedule = new Rc5KeySchedule(key);

        Assert.Equal(SequentialKeySubkeys, ReadSubkeys(schedule));
    }

    [Fact]
    public void Expand_NonWordAlignedSingleByteKey_MatchesKnownSubkeys()
    {
        var schedule = new Rc5KeySchedule([0xA5]);

        Assert.Equal(SingleByteKeySubkeys, ReadSubkeys(schedule));
    }

    [Fact]
    public void Expand_OneRound_MatchesKnownSubkeys()
    {
        byte[] key = Enumerable.Range(0, 16).Select(value => (byte)value).ToArray();

        var schedule = new Rc5KeySchedule(key, 1);

        Assert.Equal(
            [0x1AA6FA2E, 0x8D70A334, 0x0699E321, 0xF286C310],
            ReadSubkeys(schedule));
    }

    [Fact]
    public void Expand_TwentyRounds_MatchesKnownSubkeys()
    {
        byte[] key = Enumerable.Range(0, 16).Select(value => (byte)value).ToArray();

        var schedule = new Rc5KeySchedule(key, 20);
        uint[] actual = ReadSubkeys(schedule);

        Assert.Equal(
            [0x98C9276E, 0x30979FA4, 0x966BE368, 0xD7057A17, 0xDBE7412A, 0xF7B6D1BB],
            actual[..6]);
        Assert.Equal(
            [0x8CB79705, 0x02CE935B, 0x2272F8D9, 0x4765B2F6],
            actual[^4..]);
    }

    [Fact]
    public void Expand_MaximumRounds_MatchesKnownSubkeys()
    {
        byte[] key = Enumerable.Range(0, 16).Select(value => (byte)value).ToArray();

        var schedule = new Rc5KeySchedule(key, 255);
        uint[] actual = ReadSubkeys(schedule);

        Assert.Equal(
            [0x74C7C0DC, 0xD3E93F81, 0xB00740FB, 0xC8770A20, 0xC0C53FED, 0x29F35E2E],
            actual[..6]);
        Assert.Equal(
            [0x6393789E, 0x0D63191C, 0x72F1840C, 0xF7DF26CB],
            actual[^4..]);
    }

    [Fact]
    public void Expand_MaximumLengthKey_MatchesKnownSubkeys()
    {
        byte[] key = Enumerable.Range(0, 255).Select(value => (byte)value).ToArray();

        var schedule = new Rc5KeySchedule(key);
        uint[] actual = ReadSubkeys(schedule);

        Assert.Equal(
            [0x49279C08, 0xA872DB97, 0x913CF9C2, 0x0E57FBCF, 0xAAF7279D, 0xD18C66AE],
            actual[..6]);
        Assert.Equal(
            [0x4838C270, 0x32E4D44B, 0x43DC2791, 0xFF654D77],
            actual[^4..]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(12)]
    [InlineData(20)]
    [InlineData(255)]
    public void Expand_SubkeyCountDependsOnRounds(int rounds)
    {
        var schedule = new Rc5KeySchedule(new byte[16], rounds);

        Assert.Equal(rounds, schedule.Rounds);
        Assert.Equal(2 * (rounds + 1), schedule.SubkeyCount);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(16)]
    [InlineData(65)]
    [InlineData(255)]
    public void Expand_AcceptsEverySpecifiedKeyLength(int keyLength)
    {
        var schedule = new Rc5KeySchedule(new byte[keyLength]);

        Assert.Equal(keyLength, schedule.KeySizeBytes);
        Assert.Equal(26, schedule.SubkeyCount);
    }

    [Fact]
    public void Expand_SameKey_IsDeterministic()
    {
        byte[] key = [1, 2, 3, 4, 5, 6, 7, 8];

        uint[] first = ReadSubkeys(new Rc5KeySchedule(key));
        uint[] second = ReadSubkeys(new Rc5KeySchedule(key));

        Assert.Equal(first, second);
    }

    [Fact]
    public void Expand_DifferentKeys_ProduceDifferentSubkeys()
    {
        uint[] first = ReadSubkeys(new Rc5KeySchedule([1, 2, 3, 4]));
        uint[] second = ReadSubkeys(new Rc5KeySchedule([4, 3, 2, 1]));

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void Constructor_DoesNotModifyKey()
    {
        byte[] key = [1, 2, 3, 4, 5, 6, 7, 8];
        byte[] original = key[..];

        _ = new Rc5KeySchedule(key);

        Assert.Equal(original, key);
    }

    [Fact]
    public void Constructor_RejectsEmptyKey()
    {
        Assert.Throws<ArgumentException>(() => new Rc5KeySchedule([]));
    }

    [Fact]
    public void Constructor_RejectsKeyLongerThanSpecifiedMaximum()
    {
        Assert.Throws<ArgumentException>(() => new Rc5KeySchedule(new byte[256]));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(256)]
    public void Constructor_RejectsUnsupportedRoundCount(int rounds)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new Rc5KeySchedule(new byte[16], rounds));
    }

    private static uint[] ReadSubkeys(Rc5KeySchedule schedule)
    {
        return Enumerable.Range(0, schedule.SubkeyCount)
            .Select(schedule.GetSubkey)
            .ToArray();
    }
}
