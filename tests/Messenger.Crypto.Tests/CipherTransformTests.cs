namespace Messenger.Crypto.Tests;

public sealed class CipherTransformTests
{
    private static readonly byte[] FakeIv = [0x10, 0x20, 0x30, 0x40];
    private static readonly byte[] FakeDelta = [0x00, 0x00, 0x01, 0x03];
    private static readonly byte[] ModePlaintext =
        Convert.FromHexString("000102030405060708090A0B0C0D0E0F");

    public static TheoryData<CipherModeKind, string> ModeVectors =>
        new()
        {
            { CipherModeKind.Ecb, "0102030005060704090A0B080D0E0F0C" },
            { CipherModeKind.Cbc, "21324310374517254C1D2E3F10203040" },
            { CipherModeKind.Pcbc, "21324310364714254B18293A1C2D3E4F" },
            { CipherModeKind.Cfb, "20314213354715274F1C2D3E10203040" },
            { CipherModeKind.Ofb, "203142133445162748192A3B1C2D3E4F" },
            { CipherModeKind.Ctr, "20314213243547172839481B2C3D4D1F" },
            { CipherModeKind.RandomDelta, "2031421324344517283B4C1B2C3E471F" }
        };

    [Theory]
    [MemberData(nameof(ModeVectors))]
    public void Encrypt_MatchesIndependentModeVector(
        CipherModeKind mode,
        string expectedHex)
    {
        CipherTransform transform = CreateFakeTransform(mode);

        byte[] ciphertext = transform.Encrypt(ModePlaintext);

        Assert.Equal(Convert.FromHexString(expectedHex), ciphertext);
    }

    [Theory]
    [MemberData(nameof(ModeVectors))]
    public void Decrypt_MatchesIndependentModeVector(
        CipherModeKind mode,
        string ciphertextHex)
    {
        CipherTransform transform = CreateFakeTransform(mode);

        byte[] plaintext = transform.Decrypt(
            Convert.FromHexString(ciphertextHex),
            originalLength: ModePlaintext.Length);

        Assert.Equal(ModePlaintext, plaintext);
    }

    [Fact]
    public void Constructor_ExposesConfiguredProperties()
    {
        var cipher = new PermutationBlockCipher(4);
        var transform = new CipherTransform(
            cipher,
            CipherModeKind.Cbc,
            PaddingKind.Pkcs7,
            FakeIv,
            []);

        Assert.Equal(CipherModeKind.Cbc, transform.Mode);
        Assert.Equal(PaddingKind.Pkcs7, transform.Padding);
        Assert.Equal(4, transform.BlockSize);
        Assert.Equal(FakeIv, transform.IV.ToArray());
        Assert.Empty(transform.Delta.ToArray());
    }

    [Fact]
    public void RoundTrip_AllAlgorithmsModesPaddingsAndLengths()
    {
        IBlockCipher[] ciphers =
        [
            new Rc5Cipher(Enumerable.Range(0, 16).Select(value => (byte)value).ToArray()),
            new MagentaCipher(Enumerable.Range(0, 16).Select(value => (byte)value).ToArray())
        ];
        CipherModeKind[] modes = Enum.GetValues<CipherModeKind>();
        PaddingKind[] paddings = Enum.GetValues<PaddingKind>();
        int[] lengths = [0, 1, 7, 8, 9, 15, 16, 17, 31];

        foreach (IBlockCipher cipher in ciphers)
        {
            foreach (CipherModeKind mode in modes)
            {
                foreach (PaddingKind padding in paddings)
                {
                    foreach (int length in lengths)
                    {
                        byte[] input = CreateData(length);
                        CipherTransform encryptor = CreateRealTransform(cipher, mode, padding);
                        byte[] ciphertext = encryptor.Encrypt(input);
                        int? originalLength = padding == PaddingKind.Zeros
                            ? length
                            : null;

                        CipherTransform decryptor = CreateRealTransform(cipher, mode, padding);
                        byte[] restored = decryptor.Decrypt(ciphertext, originalLength);

                        Assert.Equal(input, restored);
                    }
                }
            }
        }
    }

    [Fact]
    public void LargeInput_UsesParallelIndependentBlocksAndSupportsSequentialModes()
    {
        var cipher = new Rc5Cipher(new byte[16]);
        byte[] input = CreateData(8 * 100);

        foreach (CipherModeKind mode in Enum.GetValues<CipherModeKind>())
        {
            CipherTransform encryptor = CreateRealTransform(
                cipher,
                mode,
                PaddingKind.Zeros);

            byte[] ciphertext = encryptor.Encrypt(input);
            CipherTransform decryptor = CreateRealTransform(
                cipher,
                mode,
                PaddingKind.Zeros);
            byte[] restored = decryptor.Decrypt(ciphertext, input.Length);

            Assert.Equal(input, restored);
        }
    }

    [Fact]
    public void CreateWithRandomParameters_RespectsModeRequirements()
    {
        var cipher = new Rc5Cipher(new byte[16]);

        CipherTransform ecb = CipherTransform.CreateWithRandomParameters(
            cipher,
            CipherModeKind.Ecb,
            PaddingKind.Pkcs7);
        CipherTransform cbc = CipherTransform.CreateWithRandomParameters(
            cipher,
            CipherModeKind.Cbc,
            PaddingKind.Pkcs7);
        CipherTransform randomDelta = CipherTransform.CreateWithRandomParameters(
            cipher,
            CipherModeKind.RandomDelta,
            PaddingKind.Pkcs7);

        Assert.Empty(ecb.IV.ToArray());
        Assert.Empty(ecb.Delta.ToArray());
        Assert.Equal(cipher.BlockSize, cbc.IV.Length);
        Assert.Empty(cbc.Delta.ToArray());
        Assert.Equal(cipher.BlockSize, randomDelta.IV.Length);
        Assert.Equal(cipher.BlockSize, randomDelta.Delta.Length);
        Assert.Contains(randomDelta.Delta.ToArray(), value => value != 0);
    }

    [Fact]
    public void RandomParameters_AreFreshForEachTransform()
    {
        var cipher = new Rc5Cipher(new byte[16]);

        CipherTransform first = CipherTransform.CreateWithRandomParameters(
            cipher,
            CipherModeKind.Cbc,
            PaddingKind.Pkcs7);
        CipherTransform second = CipherTransform.CreateWithRandomParameters(
            cipher,
            CipherModeKind.Cbc,
            PaddingKind.Pkcs7);

        Assert.NotEqual(first.IV.ToArray(), second.IV.ToArray());
    }

    [Fact]
    public void Encrypt_DoesNotModifyInputAndReturnsNewArray()
    {
        CipherTransform transform = CreateFakeTransform(CipherModeKind.Cbc);
        byte[] input = ModePlaintext[..];
        byte[] original = input[..];

        byte[] ciphertext = transform.Encrypt(input);

        Assert.Equal(original, input);
        Assert.NotSame(input, ciphertext);
    }

    [Fact]
    public void Encrypt_RejectsReuseWithSameIv()
    {
        CipherTransform transform = CreateFakeTransform(CipherModeKind.Ctr);

        _ = transform.Encrypt(ModePlaintext);

        Assert.Throws<InvalidOperationException>(
            () => transform.Encrypt(ModePlaintext));
    }

    [Fact]
    public void Decrypt_RejectsReuseWithSameParameters()
    {
        CipherTransform encryptor = CreateFakeTransform(CipherModeKind.Cbc);
        byte[] ciphertext = encryptor.Encrypt(ModePlaintext);
        CipherTransform decryptor = CreateFakeTransform(CipherModeKind.Cbc);
        _ = decryptor.Decrypt(ciphertext, ModePlaintext.Length);

        Assert.Throws<InvalidOperationException>(
            () => decryptor.Decrypt(ciphertext, ModePlaintext.Length));
    }

    [Fact]
    public void IndependentRandomMessages_CanBeProcessedConcurrently()
    {
        var cipher = new Rc5Cipher(new byte[16]);
        byte[][] results = new byte[64][];

        Parallel.For(
            0,
            results.Length,
            new ParallelOptions { MaxDegreeOfParallelism = 8 },
            index =>
            {
                CipherTransform encryptor = CipherTransform.CreateWithRandomParameters(
                    cipher,
                    CipherModeKind.Ctr,
                    PaddingKind.Pkcs7);
                byte[] ciphertext = encryptor.Encrypt(ModePlaintext);
                var decryptor = new CipherTransform(
                    cipher,
                    CipherModeKind.Ctr,
                    PaddingKind.Pkcs7,
                    encryptor.IV,
                    encryptor.Delta);
                results[index] = decryptor.Decrypt(ciphertext);
            });

        Assert.All(results, result => Assert.Equal(ModePlaintext, result));
    }

    [Fact]
    public void Ctr_HandlesCounterCarryAndWrap()
    {
        CipherModeKind mode = CipherModeKind.Ctr;
        byte[] iv = [0xFF, 0xFF, 0xFF, 0xFE];
        var encryptor = new CipherTransform(
            new PermutationBlockCipher(4),
            mode,
            PaddingKind.Zeros,
            iv,
            []);

        byte[] ciphertext = encryptor.Encrypt(ModePlaintext.AsSpan(0, 8));

        Assert.Equal(Convert.FromHexString("FFFEFCFCFBFAF9F8"), ciphertext);
    }

    [Fact]
    public void RandomDelta_HandlesMultiByteIncrementCarry()
    {
        CipherModeKind mode = CipherModeKind.RandomDelta;
        byte[] iv = [0x01, 0x02, 0xFF, 0xFF];
        byte[] delta = [0x00, 0x00, 0xFF, 0xFF];
        var encryptor = new CipherTransform(
            new PermutationBlockCipher(4),
            mode,
            PaddingKind.Zeros,
            iv,
            delta);

        byte[] ciphertext = encryptor.Encrypt(ModePlaintext.AsSpan(0, 12));

        Assert.Equal(Convert.FromHexString("02FEFD0207FAF8060CF6F70A"), ciphertext);
    }

    [Fact]
    public void Constructor_RejectsUnknownMode()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => CreateFakeTransform((CipherModeKind)999));
    }

    [Fact]
    public void Constructor_RejectsUnknownPadding()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new CipherTransform(
                new PermutationBlockCipher(4),
                CipherModeKind.Ecb,
                (PaddingKind)999));
    }

    [Fact]
    public void Constructor_RejectsIvForEcb()
    {
        Assert.Throws<ArgumentException>(
            () => new CipherTransform(
                new PermutationBlockCipher(4),
                CipherModeKind.Ecb,
                PaddingKind.Zeros,
                FakeIv,
                []));
    }

    [Fact]
    public void Constructor_RequiresBlockSizedIvForIvModes()
    {
        Assert.Throws<ArgumentException>(
            () => new CipherTransform(
                new PermutationBlockCipher(4),
                CipherModeKind.Cbc,
                PaddingKind.Zeros));

        Assert.Throws<ArgumentException>(
            () => new CipherTransform(
                new PermutationBlockCipher(4),
                CipherModeKind.Cbc,
                PaddingKind.Zeros,
                [1, 2, 3],
                []));
    }

    [Fact]
    public void Constructor_RequiresNonZeroBlockSizedDeltaForRandomDelta()
    {
        Assert.Throws<ArgumentException>(
            () => new CipherTransform(
                new PermutationBlockCipher(4),
                CipherModeKind.RandomDelta,
                PaddingKind.Zeros,
                FakeIv,
                []));

        Assert.Throws<ArgumentException>(
            () => new CipherTransform(
                new PermutationBlockCipher(4),
                CipherModeKind.RandomDelta,
                PaddingKind.Zeros,
                FakeIv,
                [1, 2, 3]));

        Assert.Throws<ArgumentException>(
            () => new CipherTransform(
                new PermutationBlockCipher(4),
                CipherModeKind.RandomDelta,
                PaddingKind.Zeros,
                FakeIv,
                new byte[4]));
    }

    [Fact]
    public void Constructor_RejectsDeltaForOtherModes()
    {
        Assert.Throws<ArgumentException>(
            () => new CipherTransform(
                new PermutationBlockCipher(4),
                CipherModeKind.Ctr,
                PaddingKind.Zeros,
                FakeIv,
                FakeDelta));
    }

    [Fact]
    public void Constructor_RejectsNullCipher()
    {
        Assert.Throws<ArgumentNullException>(
            () => new CipherTransform(
                null!,
                CipherModeKind.Ecb,
                PaddingKind.Zeros));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    public void Decrypt_RejectsNonBlockAlignedCiphertext(int length)
    {
        CipherTransform transform = CreateFakeTransform(CipherModeKind.Cbc);

        Assert.Throws<ArgumentException>(
            () => transform.Decrypt(new byte[length], originalLength: 0));
    }

    [Fact]
    public void Decrypt_RejectsOriginalLengthForNonZeroPadding()
    {
        CipherTransform transform = CreateFakeTransform(
            CipherModeKind.Cbc,
            PaddingKind.Pkcs7);

        Assert.Throws<ArgumentException>(
            () => transform.Decrypt(new byte[4], originalLength: 0));
    }

    [Fact]
    public void Decrypt_RejectsNegativeOriginalLength()
    {
        CipherTransform transform = CreateFakeTransform(CipherModeKind.Cbc);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => transform.Decrypt([], originalLength: -1));
    }

    [Fact]
    public void Operations_ObeyCancellationBeforeWork()
    {
        CipherTransform transform = CreateFakeTransform(CipherModeKind.Cbc);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(
            () => transform.Encrypt(ModePlaintext, cancellation.Token));
        Assert.ThrowsAny<OperationCanceledException>(
            () => transform.Decrypt(ModePlaintext, cancellationToken: cancellation.Token));
    }

    private static CipherTransform CreateFakeTransform(
        CipherModeKind mode,
        PaddingKind padding = PaddingKind.Zeros)
    {
        byte[] iv = mode == CipherModeKind.Ecb ? [] : FakeIv;
        byte[] delta = mode == CipherModeKind.RandomDelta ? FakeDelta : [];
        return new CipherTransform(
            new PermutationBlockCipher(4),
            mode,
            padding,
            iv,
            delta);
    }

    private static CipherTransform CreateRealTransform(
        IBlockCipher cipher,
        CipherModeKind mode,
        PaddingKind padding)
    {
        byte[] iv = mode == CipherModeKind.Ecb
            ? []
            : Enumerable.Range(1, cipher.BlockSize).Select(value => (byte)value).ToArray();
        byte[] delta = [];

        if (mode == CipherModeKind.RandomDelta)
        {
            delta = new byte[cipher.BlockSize];
            delta[^1] = 1;
            delta[0] = 0x80;
        }

        return new CipherTransform(cipher, mode, padding, iv, delta);
    }

    private static byte[] CreateData(int length)
    {
        return Enumerable.Range(0, length)
            .Select(index => (byte)(index * 17 + 5))
            .ToArray();
    }

    private sealed class PermutationBlockCipher : IBlockCipher
    {
        public PermutationBlockCipher(int blockSize)
        {
            BlockSize = blockSize;
        }

        public int BlockSize { get; }

        public byte[] EncryptBlock(ReadOnlySpan<byte> block)
        {
            return [.. block[1..], block[0]];
        }

        public byte[] DecryptBlock(ReadOnlySpan<byte> block)
        {
            return [block[^1], .. block[..^1]];
        }
    }
}
