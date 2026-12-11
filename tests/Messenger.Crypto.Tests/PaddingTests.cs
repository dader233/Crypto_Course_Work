using static Messenger.Crypto.PaddingKind;

namespace Messenger.Crypto.Tests;

public sealed class PaddingTests
{
    private static readonly byte[] Sample = [0x11, 0x22, 0x33, 0x44, 0x55];

    [Fact]
    public void Add_Zeros_AppendsOnlyMissingZeros()
    {
        byte[] result = Padding.Add(Sample, 8, Zeros);

        Assert.Equal([0x11, 0x22, 0x33, 0x44, 0x55, 0x00, 0x00, 0x00], result);
    }

    [Fact]
    public void Add_AnsiX923_WritesZeroesAndLength()
    {
        byte[] result = Padding.Add(Sample, 8, AnsiX923);

        Assert.Equal([0x11, 0x22, 0x33, 0x44, 0x55, 0x00, 0x00, 0x03], result);
    }

    [Fact]
    public void Add_Pkcs7_RepeatsLength()
    {
        byte[] result = Padding.Add(Sample, 8, Pkcs7);

        Assert.Equal([0x11, 0x22, 0x33, 0x44, 0x55, 0x03, 0x03, 0x03], result);
    }

    [Fact]
    public void Add_Iso10126_WritesLengthInLastByte()
    {
        byte[] result = Padding.Add(Sample, 8, Iso10126);

        Assert.Equal(8, result.Length);
        Assert.Equal(Sample, result[..Sample.Length]);
        Assert.Equal(3, result[^1]);
    }

    [Theory]
    [InlineData(Zeros, 0)]
    [InlineData(AnsiX923, 8)]
    [InlineData(Pkcs7, 8)]
    [InlineData(Iso10126, 8)]
    public void Add_WhenDataAligned_UsesExpectedExtraLength(
        PaddingKind kind,
        int extraLength)
    {
        byte[] input = [1, 2, 3, 4, 5, 6, 7, 8];

        byte[] result = Padding.Add(input, 8, kind);

        Assert.Equal(input.Length + extraLength, result.Length);
        Assert.Equal(input, result[..input.Length]);
    }

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    public void AddAndRemove_RoundTrip_AllKindsAndLengths(int blockSize)
    {
        int[] lengths = [0, 1, 7, 8, 9, 15, 16, 17, 31];
        PaddingKind[] kinds = [Zeros, AnsiX923, Pkcs7, Iso10126];

        foreach (PaddingKind kind in kinds)
        {
            foreach (int length in lengths)
            {
                byte[] input = CreateData(length);
                byte[] padded = Padding.Add(input, blockSize, kind);
                int? originalLength = kind == Zeros ? length : null;

                byte[] restored = Padding.Remove(padded, blockSize, kind, originalLength);

                Assert.Equal(input, restored);
            }
        }
    }

    [Fact]
    public void Remove_ZerosWithoutLength_TrimsTrailingZeroes()
    {
        byte[] restored = Padding.Remove([0x11, 0x22, 0, 0], 4, Zeros);

        Assert.Equal([0x11, 0x22], restored);
    }

    [Fact]
    public void Remove_ZerosWithoutLength_KeepsOneByteForZeroBlock()
    {
        byte[] restored = Padding.Remove([0, 0, 0, 0], 4, Zeros);

        Assert.Equal([0], restored);
    }

    [Fact]
    public void Remove_ZerosWithLength_RestoresTrailingZeroes()
    {
        byte[] input = [0x11, 0, 0];
        byte[] padded = Padding.Add(input, 8, Zeros);

        byte[] restored = Padding.Remove(padded, 8, Zeros, input.Length);

        Assert.Equal(input, restored);
    }

    [Fact]
    public void Add_DoesNotModifyInput()
    {
        byte[] input = [1, 2, 3];
        byte[] original = input[..];

        _ = Padding.Add(input, 8, Pkcs7);

        Assert.Equal(original, input);
    }

    [Fact]
    public void Remove_RejectsNonBlockAlignedData()
    {
        Assert.Throws<ArgumentException>(
            () => Padding.Remove([1, 2, 3], 8, Pkcs7));
    }

    [Fact]
    public void Remove_RejectsZeroPaddingLength()
    {
        Assert.Throws<ArgumentException>(
            () => Padding.Remove([1, 2, 3, 0, 0, 0, 0, 0], 8, Pkcs7));
    }

    [Fact]
    public void Remove_RejectsPaddingLongerThanBlock()
    {
        Assert.Throws<ArgumentException>(
            () => Padding.Remove([1, 2, 3, 0, 0, 0, 0, 9], 8, Pkcs7));
    }

    [Fact]
    public void Remove_RejectsCorruptedPkcs7()
    {
        Assert.Throws<ArgumentException>(
            () => Padding.Remove([1, 2, 3, 4, 4, 0, 4, 4], 8, Pkcs7));
    }

    [Fact]
    public void Remove_RejectsCorruptedAnsiX923()
    {
        Assert.Throws<ArgumentException>(
            () => Padding.Remove([1, 2, 3, 0, 0, 1, 0, 3], 8, AnsiX923));
    }

    [Fact]
    public void Remove_RejectsEmptyPaddedDataForNonZeroPadding()
    {
        Assert.Throws<ArgumentException>(
            () => Padding.Remove([], 8, Iso10126));
    }

    [Fact]
    public void Remove_RejectsWrongOriginalLengthForZeros()
    {
        Assert.Throws<ArgumentException>(
            () => Padding.Remove([1, 2, 0, 0, 0, 0, 0, 0], 8, Zeros, 9));
    }

    [Fact]
    public void Remove_RejectsNonZeroDataAfterOriginalLength()
    {
        Assert.Throws<ArgumentException>(
            () => Padding.Remove([1, 2, 0, 4, 0, 0, 0, 0], 8, Zeros, 2));
    }

    [Fact]
    public void Remove_RejectsOriginalLengthForOtherPaddings()
    {
        Assert.Throws<ArgumentException>(
            () => Padding.Remove([1, 2, 3, 0, 0, 0, 0, 5], 8, AnsiX923, 3));
    }

    [Fact]
    public void Remove_RejectsNegativeOriginalLength()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => Padding.Remove([], 8, Zeros, -1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(256)]
    public void Add_RejectsUnsupportedBlockSize(int blockSize)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => Padding.Add([], blockSize, Pkcs7));
    }

    [Fact]
    public void Add_RejectsUnknownPaddingKind()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => Padding.Add([], 8, (PaddingKind)999));
    }

    private static byte[] CreateData(int length)
    {
        byte[] data = new byte[length];
        for (int i = 0; i < data.Length; i++)
        {
            data[i] = (byte)(i + 1);
        }

        return data;
    }
}
