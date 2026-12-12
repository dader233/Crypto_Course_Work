using System.Numerics;
using System.Security.Cryptography;
using static Messenger.Crypto.DiffieHellmanGroup14;

namespace Messenger.Crypto.Tests;

public sealed class DiffieHellmanParticipantTests
{
    [Fact]
    public void Group14_MatchesRfc3526Constant()
    {
        byte[] primeBytes = Prime.ToByteArray(isUnsigned: true, isBigEndian: true);
        byte[] digest = SHA256.HashData(primeBytes);

        Assert.Equal(2048, PrimeSizeBits);
        Assert.Equal(256, PrimeSizeBytes);
        Assert.Equal(2, Generator);
        Assert.Equal(256, primeBytes.Length);
        Assert.Equal(
            Convert.FromHexString("D66436F79BBD6B2E38C0FFBD079BE904D2641415E2E67140E09448BE9A60890E"),
            digest);
    }

    [Fact]
    public void CreateEphemeral_ProducesValidSubgroupPublicValues()
    {
        using DiffieHellmanParticipant first = DiffieHellmanParticipant.CreateEphemeral();
        using DiffieHellmanParticipant second = DiffieHellmanParticipant.CreateEphemeral();

        AssertValidPublicKey(first.PublicKey);
        AssertValidPublicKey(second.PublicKey);
        Assert.NotEqual(first.PublicKey.ToArray(), second.PublicKey.ToArray());
    }

    [Theory]
    [InlineData(16)]
    [InlineData(24)]
    [InlineData(32)]
    public void AgreeOnSessionKey_EphemeralParticipantsAgree(int keyLength)
    {
        using DiffieHellmanParticipant first = DiffieHellmanParticipant.CreateEphemeral();
        using DiffieHellmanParticipant second = DiffieHellmanParticipant.CreateEphemeral();

        byte[] firstKey = first.AgreeOnSessionKey(second.PublicKey, keyLength);
        byte[] secondKey = second.AgreeOnSessionKey(first.PublicKey, keyLength);

        Assert.Equal(keyLength, firstKey.Length);
        Assert.Equal(firstKey, secondKey);
    }

    [Theory]
    [InlineData(16, "0501D57AAB688185F868D76DDC73D802")]
    [InlineData(24, "DF8DFDEBB5FE40720501D57AAB688185F868D76DDC73D802")]
    [InlineData(32, "C887D0EE90EE8E38DF8DFDEBB5FE40720501D57AAB688185F868D76DDC73D802")]
    public void AgreeOnSessionKey_ReturnsRawTailOfKnownSharedSecret(
        int keyLength,
        string expectedHex)
    {
        byte[] firstExponent = Enumerable.Range(1, 32).Select(value => (byte)value).ToArray();
        byte[] secondExponent = Enumerable.Range(33, 32).Select(value => (byte)value).ToArray();
        using DiffieHellmanParticipant first =
            DiffieHellmanParticipant.CreateForTesting(firstExponent);
        using DiffieHellmanParticipant second =
            DiffieHellmanParticipant.CreateForTesting(secondExponent);

        byte[] firstKey = first.AgreeOnSessionKey(second.PublicKey, keyLength);
        byte[] secondKey = second.AgreeOnSessionKey(first.PublicKey, keyLength);

        Assert.Equal(Convert.FromHexString(expectedHex), firstKey);
        Assert.Equal(firstKey, secondKey);
    }

    [Fact]
    public void AgreeOnSessionKey_DefaultsToSixteenBytes()
    {
        using DiffieHellmanParticipant first = DiffieHellmanParticipant.CreateEphemeral();
        using DiffieHellmanParticipant second = DiffieHellmanParticipant.CreateEphemeral();

        byte[] key = first.AgreeOnSessionKey(second.PublicKey);

        Assert.Equal(16, key.Length);
        Assert.Equal(key, second.AgreeOnSessionKey(first.PublicKey));
    }

    [Fact]
    public void AgreeOnSessionKey_IsDeterministicForSameParticipantAndPeer()
    {
        using DiffieHellmanParticipant first = DiffieHellmanParticipant.CreateEphemeral();
        using DiffieHellmanParticipant second = DiffieHellmanParticipant.CreateEphemeral();

        byte[] firstKey = first.AgreeOnSessionKey(second.PublicKey);
        byte[] secondKey = first.AgreeOnSessionKey(second.PublicKey);

        Assert.Equal(firstKey, secondKey);
    }

    [Fact]
    public void AgreeOnSessionKey_SupportsConcurrentCalls()
    {
        using DiffieHellmanParticipant first = DiffieHellmanParticipant.CreateEphemeral();
        using DiffieHellmanParticipant second = DiffieHellmanParticipant.CreateEphemeral();
        byte[] expected = first.AgreeOnSessionKey(second.PublicKey);
        byte[][] results = new byte[16][];

        Parallel.For(
            0,
            results.Length,
            index => results[index] = first.AgreeOnSessionKey(second.PublicKey));

        Assert.All(results, result => Assert.Equal(expected, result));
    }

    [Fact]
    public async Task AgreeOnSessionKey_RacingWithDispose_ReturnsCorrectKeyOrThrows()
    {
        for (int iteration = 0; iteration < 32; iteration++)
        {
            using DiffieHellmanParticipant peer = DiffieHellmanParticipant.CreateEphemeral();
            DiffieHellmanParticipant participant = DiffieHellmanParticipant.CreateEphemeral();
            byte[] expected = participant.AgreeOnSessionKey(peer.PublicKey);
            using var start = new ManualResetEventSlim(initialState: false);

            Task<byte[]> keyTask = Task.Run(() =>
            {
                start.Wait();
                return participant.AgreeOnSessionKey(peer.PublicKey);
            });
            Task disposeTask = Task.Run(() =>
            {
                start.Wait();
                participant.Dispose();
            });

            start.Set();
            await disposeTask;

            try
            {
                byte[] actual = await keyTask;
                Assert.Equal(expected, actual);
            }
            catch (ObjectDisposedException)
            {
                // Dispose won the race before the operation acquired the lock.
            }
            finally
            {
                participant.Dispose();
            }
        }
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
    [InlineData(64)]
    public void AgreeOnSessionKey_RejectsUnsupportedKeyLength(int keyLength)
    {
        using DiffieHellmanParticipant first = DiffieHellmanParticipant.CreateEphemeral();
        using DiffieHellmanParticipant second = DiffieHellmanParticipant.CreateEphemeral();

        Assert.Throws<ArgumentOutOfRangeException>(
            () => first.AgreeOnSessionKey(second.PublicKey, keyLength));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(255)]
    [InlineData(257)]
    public void AgreeOnSessionKey_RejectsWrongPeerValueLength(int length)
    {
        using DiffieHellmanParticipant participant = DiffieHellmanParticipant.CreateEphemeral();

        Assert.Throws<ArgumentException>(
            () => participant.AgreeOnSessionKey(new byte[length]));
    }

    [Fact]
    public void AgreeOnSessionKey_RejectsInvalidPeerValues()
    {
        using DiffieHellmanParticipant participant = DiffieHellmanParticipant.CreateEphemeral();

        AssertInvalidPeer(participant, BigInteger.Zero);
        AssertInvalidPeer(participant, BigInteger.One);
        AssertInvalidPeer(participant, Prime - BigInteger.One);
        AssertInvalidPeer(participant, Prime);
        AssertInvalidPeer(participant, Prime - 3);
    }

    [Fact]
    public void Dispose_RemovesAbilityToUseParticipantAndIsIdempotent()
    {
        DiffieHellmanParticipant first = DiffieHellmanParticipant.CreateEphemeral();
        using DiffieHellmanParticipant second = DiffieHellmanParticipant.CreateEphemeral();

        first.Dispose();
        first.Dispose();

        Assert.Throws<ObjectDisposedException>(() => first.PublicKey.ToArray());
        Assert.Throws<ObjectDisposedException>(
            () => first.AgreeOnSessionKey(second.PublicKey));
    }

    private static void AssertInvalidPeer(
        DiffieHellmanParticipant participant,
        BigInteger peerValue)
    {
        byte[] encoded = ToFixedLength(peerValue);

        Assert.Throws<CryptographicException>(
            () => participant.AgreeOnSessionKey(encoded));
    }

    private static void AssertValidPublicKey(ReadOnlySpan<byte> encoded)
    {
        Assert.Equal(PrimeSizeBytes, encoded.Length);

        BigInteger value = new(encoded, isUnsigned: true, isBigEndian: true);
        Assert.True(value > BigInteger.One);
        Assert.True(value < Prime - BigInteger.One);
        Assert.Equal(BigInteger.One, BigInteger.ModPow(value, SubgroupOrder, Prime));
    }

    private static byte[] ToFixedLength(BigInteger value)
    {
        byte[] bytes = value.ToByteArray(isUnsigned: true, isBigEndian: true);
        byte[] result = new byte[PrimeSizeBytes];
        bytes.CopyTo(result, result.Length - bytes.Length);
        return result;
    }
}
