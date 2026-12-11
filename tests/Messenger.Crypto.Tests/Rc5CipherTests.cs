namespace Messenger.Crypto.Tests;

public sealed class Rc5CipherTests
{
    public static TheoryData<string, string, string> PublishedVectors =>
        new()
        {
            {
                "00000000000000000000000000000000",
                "0000000000000000",
                "21A5DBEE154B8F6D"
            },
            {
                "915F4619BE41B2516355A50110A9CE91",
                "21A5DBEE154B8F6D",
                "F7C013AC5B2B8952"
            },
            {
                "783348E75AEB0F2FD7B169BB8DC16787",
                "F7C013AC5B2B8952",
                "2F42B3B70369FC92"
            },
            {
                "DC49DB1375A5584F6485B413B5F12BAF",
                "2F42B3B70369FC92",
                "65C178B284D197CC"
            },
            {
                "5269F149D41BA0152497574D7F153125",
                "65C178B284D197CC",
                "EB44E415DA319824"
            }
        };

    [Fact]
    public void BlockSize_IsEightBytes()
    {
        var cipher = new Rc5Cipher(new byte[16]);

        Assert.Equal(8, cipher.BlockSize);
        Assert.Equal(12, cipher.Rounds);
        Assert.IsAssignableFrom<IBlockCipher>(cipher);
    }

    [Theory]
    [MemberData(nameof(PublishedVectors))]
    public void EncryptBlock_MatchesPublishedVectors(
        string keyHex,
        string plaintextHex,
        string ciphertextHex)
    {
        var cipher = new Rc5Cipher(Convert.FromHexString(keyHex));

        byte[] ciphertext = cipher.EncryptBlock(Convert.FromHexString(plaintextHex));

        Assert.Equal(Convert.FromHexString(ciphertextHex), ciphertext);
    }

    [Theory]
    [MemberData(nameof(PublishedVectors))]
    public void DecryptBlock_MatchesPublishedVectors(
        string keyHex,
        string plaintextHex,
        string ciphertextHex)
    {
        var cipher = new Rc5Cipher(Convert.FromHexString(keyHex));

        byte[] plaintext = cipher.DecryptBlock(Convert.FromHexString(ciphertextHex));

        Assert.Equal(Convert.FromHexString(plaintextHex), plaintext);
    }

    [Fact]
    public void EncryptBlock_TwentyRoundProfile_MatchesPublishedVector()
    {
        var cipher = new Rc5Cipher(
            Enumerable.Range(0, 16).Select(value => (byte)value).ToArray(),
            rounds: 20);

        byte[] ciphertext = cipher.EncryptBlock(
            Convert.FromHexString("0001020304050607"));

        Assert.Equal(Convert.FromHexString("2A0EDC0E9431FF73"), ciphertext);
    }

    [Fact]
    public void EncryptAndDecrypt_RoundTrip_VariousKeysRoundsAndBlocks()
    {
        byte[][] keys =
        [
            new byte[16],
            [0xA5],
            [1, 2, 3, 4, 5],
            Enumerable.Range(0, 16).Select(value => (byte)value).ToArray(),
            Enumerable.Range(0, 255).Select(value => (byte)value).ToArray()
        ];
        int[] rounds = [1, 2, 12, 20, 255];
        byte[][] blocks =
        [
            [0, 0, 0, 0, 0, 0, 0, 0],
            [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF],
            [0x80, 0, 0, 0, 0, 0, 0, 1],
            [1, 2, 3, 4, 5, 6, 7, 8]
        ];

        foreach (byte[] key in keys)
        {
            foreach (int roundCount in rounds)
            {
                var cipher = new Rc5Cipher(key, roundCount);

                foreach (byte[] block in blocks)
                {
                    byte[] ciphertext = cipher.EncryptBlock(block);
                    byte[] restored = cipher.DecryptBlock(ciphertext);

                    Assert.Equal(block, restored);
                }
            }
        }
    }

    [Fact]
    public void EncryptBlock_DoesNotModifyInputAndReturnsNewArray()
    {
        var cipher = new Rc5Cipher(new byte[16]);
        byte[] block = [1, 2, 3, 4, 5, 6, 7, 8];
        byte[] original = block[..];

        byte[] ciphertext = cipher.EncryptBlock(block);

        Assert.Equal(original, block);
        Assert.NotSame(block, ciphertext);
    }

    [Fact]
    public void EncryptBlock_IsThreadSafe()
    {
        var cipher = new Rc5Cipher(new byte[16]);
        byte[] block = new byte[cipher.BlockSize];
        byte[] expected = Convert.FromHexString("21A5DBEE154B8F6D");
        byte[][] results = new byte[64][];

        Parallel.For(
            0,
            results.Length,
            new ParallelOptions { MaxDegreeOfParallelism = 8 },
            index => results[index] = cipher.EncryptBlock(block));

        Assert.All(results, result => Assert.Equal(expected, result));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(9)]
    [InlineData(16)]
    public void EncryptBlock_RejectsInvalidBlockLength(int blockLength)
    {
        var cipher = new Rc5Cipher(new byte[16]);

        Assert.Throws<ArgumentException>(
            () => cipher.EncryptBlock(new byte[blockLength]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(9)]
    [InlineData(16)]
    public void DecryptBlock_RejectsInvalidBlockLength(int blockLength)
    {
        var cipher = new Rc5Cipher(new byte[16]);

        Assert.Throws<ArgumentException>(
            () => cipher.DecryptBlock(new byte[blockLength]));
    }
}
