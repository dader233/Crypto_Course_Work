namespace Messenger.Crypto.Tests;

public sealed class MagentaCipherTests
{
    public static TheoryData<string, string, string> KnownVectors =>
        new()
        {
            {
                "FFFEFDFCFBFAF9F8F7F6F5F4F3F2F1F0",
                "000102030405060708090A0B0C0D0E0F",
                "0909105491F0EF3D363EAE828A504E2B"
            },
            {
                "00000000000000000000000000000000",
                "00000000000000000000000000000000",
                "CA7D2B729FF35FBD75E8C72E8049F7D4"
            },
            {
                "00000000000000000000000000000000",
                "80000000000000000000000000000000",
                "F6B50C496E9A97ABE925DA2E7C891974"
            },
            {
                "80000000000000000000000000000000",
                "00000000000000000000000000000000",
                "D923FF2B95212CA5581693F71137AAFA"
            },
            {
                "40000000000000000000000000000000",
                "00000000000000000000000000000000",
                "462E3204FCEE82BEAE4FA8CB66696502"
            },
            {
                "000000000000000000000000000000000000000000000000",
                "00000000000000000000000000000000",
                "CA7D2B729FF35FBD75E8C72E8049F7D4"
            },
            {
                "800000000000000000000000000000000000000000000000",
                "00000000000000000000000000000000",
                "588EBEE01DDF366998F50D3FF58BEAEC"
            },
            {
                "0000000000000000000000000000000000000000000000000000000000000000",
                "00000000000000000000000000000000",
                "F0F66C085C77CA9433C95E0300C71891"
            },
            {
                "8000000000000000000000000000000000000000000000000000000000000000",
                "00000000000000000000000000000000",
                "9A199E39C2DF1F1C17CEA243F8E5147E"
            }
        };

    [Fact]
    public void BlockAndKeyProperties_AreExposedCorrectly()
    {
        var cipher128 = new MagentaCipher(new byte[16]);
        var cipher192 = new MagentaCipher(new byte[24]);
        var cipher256 = new MagentaCipher(new byte[32]);

        Assert.Equal(16, cipher128.BlockSize);
        Assert.Equal(16, cipher128.KeySizeBytes);
        Assert.Equal(6, cipher128.RoundCount);
        Assert.Equal(24, cipher192.KeySizeBytes);
        Assert.Equal(6, cipher192.RoundCount);
        Assert.Equal(32, cipher256.KeySizeBytes);
        Assert.Equal(8, cipher256.RoundCount);
        Assert.IsAssignableFrom<IBlockCipher>(cipher128);
    }

    [Theory]
    [MemberData(nameof(KnownVectors))]
    public void EncryptBlock_MatchesKnownVectors(
        string keyHex,
        string plaintextHex,
        string ciphertextHex)
    {
        var cipher = new MagentaCipher(Convert.FromHexString(keyHex));

        byte[] ciphertext = cipher.EncryptBlock(Convert.FromHexString(plaintextHex));

        Assert.Equal(Convert.FromHexString(ciphertextHex), ciphertext);
    }

    [Theory]
    [MemberData(nameof(KnownVectors))]
    public void DecryptBlock_MatchesKnownVectors(
        string keyHex,
        string plaintextHex,
        string ciphertextHex)
    {
        var cipher = new MagentaCipher(Convert.FromHexString(keyHex));

        byte[] plaintext = cipher.DecryptBlock(Convert.FromHexString(ciphertextHex));

        Assert.Equal(Convert.FromHexString(plaintextHex), plaintext);
    }

    [Theory]
    [InlineData(16, "BDEFAA333B1713124B674733ABF4A915")]
    [InlineData(24, "B670662991681A8C7FF54F0950C77779")]
    [InlineData(32, "11345DE72C2E1159BD4B80712C7B6A65")]
    public void EncryptBlock_NonZeroSequentialKeys_MatchReference(
        int keyLength,
        string expectedHex)
    {
        byte[] key = Enumerable.Range(0, keyLength).Select(value => (byte)value).ToArray();
        byte[] block = Enumerable.Range(0, 16).Select(value => (byte)value).ToArray();
        var cipher = new MagentaCipher(key);

        byte[] ciphertext = cipher.EncryptBlock(block);

        Assert.Equal(Convert.FromHexString(expectedHex), ciphertext);
    }

    [Fact]
    public void EncryptAndDecrypt_RoundTrip_AllKeySizesAndBoundaryBlocks()
    {
        int[] keyLengths = [16, 24, 32];
        byte[][] blocks =
        [
            new byte[16],
            Enumerable.Repeat((byte)0xFF, 16).ToArray(),
            [0x80, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
            Enumerable.Range(0, 16).Select(value => (byte)value).ToArray()
        ];

        foreach (int keyLength in keyLengths)
        {
            byte[] key = Enumerable.Range(0, keyLength)
                .Select(value => (byte)(value * 37 + 11))
                .ToArray();
            var cipher = new MagentaCipher(key);

            foreach (byte[] block in blocks)
            {
                byte[] ciphertext = cipher.EncryptBlock(block);
                byte[] restored = cipher.DecryptBlock(ciphertext);

                Assert.Equal(block, restored);
            }
        }
    }

    [Fact]
    public void EncryptBlock_DoesNotModifyInputAndReturnsNewArray()
    {
        var cipher = new MagentaCipher(new byte[16]);
        byte[] block = Enumerable.Range(0, 16).Select(value => (byte)value).ToArray();
        byte[] original = block[..];

        byte[] ciphertext = cipher.EncryptBlock(block);

        Assert.Equal(original, block);
        Assert.NotSame(block, ciphertext);
    }

    [Fact]
    public void EncryptBlock_IsThreadSafe()
    {
        var cipher = new MagentaCipher(new byte[16]);
        byte[] block = new byte[16];
        byte[] expected = Convert.FromHexString("CA7D2B729FF35FBD75E8C72E8049F7D4");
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
    [InlineData(8)]
    [InlineData(15)]
    [InlineData(17)]
    [InlineData(32)]
    public void EncryptBlock_RejectsInvalidBlockLength(int blockLength)
    {
        var cipher = new MagentaCipher(new byte[16]);

        Assert.Throws<ArgumentException>(
            () => cipher.EncryptBlock(new byte[blockLength]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    [InlineData(15)]
    [InlineData(17)]
    [InlineData(32)]
    public void DecryptBlock_RejectsInvalidBlockLength(int blockLength)
    {
        var cipher = new MagentaCipher(new byte[16]);

        Assert.Throws<ArgumentException>(
            () => cipher.DecryptBlock(new byte[blockLength]));
    }
}
