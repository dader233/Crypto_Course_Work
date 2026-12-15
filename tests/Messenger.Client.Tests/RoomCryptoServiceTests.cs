using System.Text;
using Messenger.Client.Services;
using Messenger.Client.Tests.Fakes;
using Messenger.Contracts.Rooms;
using Messenger.Crypto;

namespace Messenger.Client.Tests;

public sealed class RoomCryptoServiceTests
{
    [Fact]
    public async Task CreateJoinAndEncrypt_RoundTripsAllParameters()
    {
        Guid creatorId = Guid.NewGuid();
        Guid partnerId = Guid.NewGuid();
        const string text = "Привет, мир!\nВторая строка.\0";
        RoomResponse? created = null;
        RoomResponse? joined = null;
        var api = new FakeMessengerApiClient
        {
            CreateRoomHandler = (_, request) =>
            {
                created = new RoomResponse(
                    Guid.NewGuid(),
                    creatorId,
                    request.PartnerId,
                    request.CreatorPublicKey.ToArray(),
                    null,
                    request.Algorithm,
                    request.Mode,
                    request.Padding,
                    RoomStatus.Pending,
                    CreatorConnected: true,
                    PartnerConnected: false,
                    DateTimeOffset.UtcNow,
                    null,
                    null);
                return Task.FromResult(created);
            },
            JoinRoomHandler = (_, _, request) =>
            {
                RoomResponse pending = created
                    ?? throw new InvalidOperationException("Комната ещё не создана.");
                joined = pending with
                {
                    PartnerPublicKey = request.PartnerPublicKey.ToArray(),
                    Status = RoomStatus.Active,
                    PartnerConnected = true,
                    ActivatedAtUtc = DateTimeOffset.UtcNow
                };
                return Task.FromResult(joined);
            }
        };
        using var creatorCrypto = new RoomCryptoService(api);
        using var partnerCrypto = new RoomCryptoService(api);

        foreach (RoomAlgorithm algorithm in Enum.GetValues<RoomAlgorithm>())
        {
            foreach (RoomCipherMode mode in Enum.GetValues<RoomCipherMode>())
            {
                foreach (RoomPadding padding in Enum.GetValues<RoomPadding>())
                {
                    await VerifyRoundTripAsync(
                        api,
                        creatorCrypto,
                        partnerCrypto,
                        creatorId,
                        partnerId,
                        algorithm,
                        mode,
                        padding,
                        text);
                }
            }
        }

        Assert.NotNull(created);
        Assert.NotNull(joined);
    }

    [Fact]
    public async Task CustomKeySizesAndRounds_RoundTrip()
    {
        Guid creatorId = Guid.NewGuid();
        Guid partnerId = Guid.NewGuid();
        RoomResponse? created = null;
        var api = new FakeMessengerApiClient
        {
            CreateRoomHandler = (_, request) =>
            {
                created = RoomResponseFor(request, creatorId);
                return Task.FromResult(created);
            },
            JoinRoomHandler = (_, _, request) =>
                Task.FromResult(created! with
                {
                    PartnerPublicKey = request.PartnerPublicKey.ToArray(),
                    Status = RoomStatus.Active,
                    PartnerConnected = true
                })
        };
        using var creatorCrypto = new RoomCryptoService(api);
        using var partnerCrypto = new RoomCryptoService(api);
        (RoomAlgorithm Algorithm, int KeySize, int? Rounds)[] cases =
        [
            (RoomAlgorithm.Rc5, 16, 1),
            (RoomAlgorithm.Rc5, 24, 12),
            (RoomAlgorithm.Rc5, 32, 255),
            (RoomAlgorithm.Magenta, 16, null),
            (RoomAlgorithm.Magenta, 24, null),
            (RoomAlgorithm.Magenta, 32, null)
        ];

        foreach (var item in cases)
        {
            await VerifyRoundTripAsync(
                api,
                creatorCrypto,
                partnerCrypto,
                creatorId,
                partnerId,
                item.Algorithm,
                RoomCipherMode.Cbc,
                RoomPadding.Pkcs7,
                $"custom-{item.Algorithm}-{item.KeySize}-{item.Rounds}",
                item.KeySize,
                item.Rounds);
        }
    }

    [Fact]
    public async Task RetainActiveSessionKeys_RemovesClosedRoomButKeepsPendingOffer()
    {
        Guid creatorId = Guid.NewGuid();
        Guid partnerId = Guid.NewGuid();
        RoomResponse? created = null;
        var api = new FakeMessengerApiClient
        {
            CreateRoomHandler = (_, request) =>
            {
                created = RoomResponseFor(request, creatorId);
                return Task.FromResult(created);
            },
            JoinRoomHandler = (_, _, request) =>
                Task.FromResult(created! with
                {
                    PartnerPublicKey = request.PartnerPublicKey.ToArray(),
                    Status = RoomStatus.Active,
                    PartnerConnected = true
                })
        };
        using var creatorCrypto = new RoomCryptoService(api);
        using var partnerCrypto = new RoomCryptoService(api);
        RoomResponse pending = await creatorCrypto.CreateRoomAsync(
            "creator",
            partnerId,
            RoomAlgorithm.Rc5,
            RoomCipherMode.Cbc,
            RoomPadding.Pkcs7);
        creatorCrypto.RetainActiveSessionKeys([]);
        RoomResponse active = await partnerCrypto.JoinRoomAsync("partner", pending);
        Assert.True(creatorCrypto.TrySyncActiveRoom(active));
        Assert.True(creatorCrypto.HasSessionKey(pending.RoomId));
        Assert.True(partnerCrypto.HasSessionKey(pending.RoomId));

        creatorCrypto.RetainActiveSessionKeys([]);
        partnerCrypto.RetainActiveSessionKeys([]);

        Assert.False(creatorCrypto.HasSessionKey(pending.RoomId));
        Assert.False(partnerCrypto.HasSessionKey(pending.RoomId));
    }

    [Fact]
    public async Task JoinRoom_RetryKeepsSamePublicKey()
    {
        Guid creatorId = Guid.NewGuid();
        Guid partnerId = Guid.NewGuid();
        using DiffieHellmanParticipant creatorParticipant =
            DiffieHellmanParticipant.CreateEphemeral();
        var room = new RoomResponse(
            Guid.NewGuid(),
            creatorId,
            partnerId,
            creatorParticipant.PublicKey.ToArray(),
            null,
            RoomAlgorithm.Rc5,
            RoomCipherMode.Cbc,
            RoomPadding.Pkcs7,
            RoomStatus.Pending,
            CreatorConnected: true,
            PartnerConnected: false,
            DateTimeOffset.UtcNow,
            null,
            null);
        var sentKeys = new List<byte[]>();
        int calls = 0;
        var api = new FakeMessengerApiClient
        {
            JoinRoomHandler = (_, _, request) =>
            {
                calls++;
                sentKeys.Add(request.PartnerPublicKey.ToArray());
                if (calls == 1)
                {
                    throw new ApiException(
                        statusCode: null,
                        "Сеть недоступна.");
                }

                return Task.FromResult(room with
                {
                    Status = RoomStatus.Active,
                    PartnerConnected = true,
                    PartnerPublicKey = request.PartnerPublicKey.ToArray()
                });
            }
        };
        using var crypto = new RoomCryptoService(api);

        await Assert.ThrowsAsync<ApiException>(() => crypto.JoinRoomAsync("token", room));
        await crypto.JoinRoomAsync("token", room);

        Assert.Equal(2, sentKeys.Count);
        Assert.Equal(sentKeys[0], sentKeys[1]);
    }

    [Fact]
    public async Task Clear_RemovesSessionKey()
    {
        Guid creatorId = Guid.NewGuid();
        Guid partnerId = Guid.NewGuid();
        RoomResponse? created = null;
        var api = new FakeMessengerApiClient
        {
            CreateRoomHandler = (_, request) =>
            {
                created = RoomResponseFor(request, creatorId);
                return Task.FromResult(created);
            },
            JoinRoomHandler = (_, _, request) =>
                Task.FromResult(created! with
                {
                    PartnerPublicKey = request.PartnerPublicKey.ToArray(),
                    Status = RoomStatus.Active
                })
        };
        using var creatorCrypto = new RoomCryptoService(api);
        using var partnerCrypto = new RoomCryptoService(api);
        RoomResponse pending = await creatorCrypto.CreateRoomAsync(
            "creator",
            partnerId,
            RoomAlgorithm.Rc5,
            RoomCipherMode.Cbc,
            RoomPadding.Pkcs7);
        RoomResponse active = await partnerCrypto.JoinRoomAsync("partner", pending);
        Assert.True(creatorCrypto.TrySyncActiveRoom(active));
        Assert.True(creatorCrypto.HasSessionKey(pending.RoomId));

        creatorCrypto.Clear();

        Assert.False(creatorCrypto.HasSessionKey(pending.RoomId));
        Assert.Throws<SessionKeyUnavailableException>(() => creatorCrypto.EncryptText(
            pending.RoomId,
            RoomAlgorithm.Rc5,
            RoomCipherMode.Cbc,
            RoomPadding.Pkcs7,
            "text"));
    }

    [Fact]
    public async Task Ciphertext_DoesNotContainPlaintextOrJsonText()
    {
        const string text = "Секретное сообщение 17";
        Guid creatorId = Guid.NewGuid();
        Guid partnerId = Guid.NewGuid();
        RoomResponse? created = null;
        var api = new FakeMessengerApiClient
        {
            CreateRoomHandler = (_, request) =>
            {
                created = RoomResponseFor(request, creatorId);
                return Task.FromResult(created);
            },
            JoinRoomHandler = (_, _, request) =>
                Task.FromResult(created! with
                {
                    PartnerPublicKey = request.PartnerPublicKey.ToArray(),
                    Status = RoomStatus.Active
                })
        };
        using var creatorCrypto = new RoomCryptoService(api);
        using var partnerCrypto = new RoomCryptoService(api);
        RoomResponse pending = await creatorCrypto.CreateRoomAsync(
            "creator",
            partnerId,
            RoomAlgorithm.Magenta,
            RoomCipherMode.Cbc,
            RoomPadding.Pkcs7);
        RoomResponse active = await partnerCrypto.JoinRoomAsync("partner", pending);
        creatorCrypto.TrySyncActiveRoom(active);

        EncryptedTextPayload encrypted = creatorCrypto.EncryptText(
            pending.RoomId,
            RoomAlgorithm.Magenta,
            RoomCipherMode.Cbc,
            RoomPadding.Pkcs7,
            text);

        Assert.False(encrypted.Ciphertext.AsSpan().IndexOf(
            Encoding.UTF8.GetBytes(text)) >= 0);
        Assert.DoesNotContain(
            "Секретное сообщение",
            Encoding.UTF8.GetString(encrypted.Ciphertext));
    }

    private static async Task VerifyRoundTripAsync(
        FakeMessengerApiClient api,
        RoomCryptoService creatorCrypto,
        RoomCryptoService partnerCrypto,
        Guid creatorId,
        Guid partnerId,
        RoomAlgorithm algorithm,
        RoomCipherMode mode,
        RoomPadding padding,
        string text,
        int keySizeBytes = 16,
        int? rounds = 12)
    {
        RoomResponse pending = await creatorCrypto.CreateRoomAsync(
            "creator-token",
            partnerId,
            algorithm,
            mode,
            padding,
            keySizeBytes,
            rounds);
        RoomResponse active = await partnerCrypto.JoinRoomAsync(
            "partner-token",
            pending);
        Assert.True(creatorCrypto.TrySyncActiveRoom(active));
        Assert.True(creatorCrypto.HasSessionKey(pending.RoomId));
        Assert.True(partnerCrypto.HasSessionKey(pending.RoomId));

        EncryptedTextPayload fromCreator = creatorCrypto.EncryptText(
            pending.RoomId,
            algorithm,
            mode,
            padding,
            text,
            pending.Rounds);
        Assert.Equal(
            text,
            partnerCrypto.DecryptText(
                pending.RoomId,
                algorithm,
                mode,
                padding,
                fromCreator.InitializationVector,
                fromCreator.Delta ?? [],
                fromCreator.Ciphertext,
                pending.Rounds));

        EncryptedTextPayload fromPartner = partnerCrypto.EncryptText(
            pending.RoomId,
            algorithm,
            mode,
            padding,
            text,
            pending.Rounds);
        Assert.Equal(
            text,
            creatorCrypto.DecryptText(
                pending.RoomId,
                algorithm,
                mode,
                padding,
                fromPartner.InitializationVector,
                fromPartner.Delta ?? [],
                fromPartner.Ciphertext,
                pending.Rounds));
    }

    private static RoomResponse RoomResponseFor(
        CreateRoomRequest request,
        Guid creatorId)
    {
        return new RoomResponse(
            Guid.NewGuid(),
            creatorId,
            request.PartnerId,
            request.CreatorPublicKey.ToArray(),
            null,
            request.Algorithm,
            request.Mode,
            request.Padding,
            RoomStatus.Pending,
            CreatorConnected: true,
            PartnerConnected: false,
            DateTimeOffset.UtcNow,
            null,
            null,
            request.KeySizeBytes,
            request.Rounds);
    }
}
