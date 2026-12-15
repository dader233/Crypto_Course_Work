using Messenger.Contracts.Rooms;
using Messenger.Server.Rooms;

namespace Messenger.Server.Tests.Rooms;

public sealed class RoomTests
{
    private static readonly byte[] CreatorKey = CreateKey(0x20);
    private static readonly byte[] PartnerKey = CreateKey(0x80);

    [Fact]
    public void Create_StartsPendingWithOnlyCreatorConnected()
    {
        Guid creator = Guid.NewGuid();
        Guid partner = Guid.NewGuid();
        DateTimeOffset now = DateTimeOffset.UtcNow;

        Room room = Room.Create(
            creator,
            partner,
            CreatorKey,
            RoomAlgorithm.Rc5,
            RoomCipherMode.Cbc,
            RoomPadding.Pkcs7,
            now);

        Assert.Equal(RoomStatus.Pending, room.Status);
        Assert.True(room.CreatorConnected);
        Assert.False(room.PartnerConnected);
        Assert.Null(room.PartnerPublicKey);
        Assert.Null(room.ActivatedAtUtc);
        Assert.NotSame(CreatorKey, room.CreatorPublicKey);
    }

    [Fact]
    public void Join_ByPartner_ActivatesRoomAndKeepsPublicKey()
    {
        Room room = CreateRoom();
        DateTimeOffset activatedAt = DateTimeOffset.UtcNow.AddMinutes(1);

        bool joined = room.Join(room.PartnerId, PartnerKey, activatedAt);

        Assert.True(joined);
        Assert.Equal(RoomStatus.Active, room.Status);
        Assert.Equal(PartnerKey, room.PartnerPublicKey);
        Assert.True(room.PartnerConnected);
        Assert.Equal(activatedAt, room.ActivatedAtUtc);
    }

    [Fact]
    public void Join_WithSameKeyIsIdempotentAndDifferentKeyIsRejected()
    {
        Room room = CreateRoom();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Assert.True(room.Join(room.PartnerId, PartnerKey, now));

        Assert.True(room.Join(room.PartnerId, PartnerKey, now.AddMinutes(1)));
        Assert.Throws<InvalidOperationException>(
            () => room.Join(room.PartnerId, CreateKey(0x90), now.AddMinutes(2)));
    }

    [Fact]
    public void ConnectAndDisconnect_ChangeOnlyRequestedParticipant()
    {
        Room room = CreateRoom();
        room.Join(room.PartnerId, PartnerKey, DateTimeOffset.UtcNow);

        room.SetConnected(room.CreatorId, false);
        Assert.False(room.CreatorConnected);
        Assert.True(room.PartnerConnected);

        room.SetConnected(room.CreatorId, true);
        room.SetConnected(room.PartnerId, false);
        Assert.True(room.CreatorConnected);
        Assert.False(room.PartnerConnected);
    }

    [Fact]
    public void Close_OnlyCreatorCanCloseAndRoomCannotBeReopened()
    {
        Room room = CreateRoom();
        room.Join(room.PartnerId, PartnerKey, DateTimeOffset.UtcNow);
        DateTimeOffset closedAt = DateTimeOffset.UtcNow.AddMinutes(2);

        Assert.Throws<UnauthorizedAccessException>(
            () => room.Close(room.PartnerId, closedAt));
        room.Close(room.CreatorId, closedAt);

        Assert.Equal(RoomStatus.Closed, room.Status);
        Assert.False(room.CreatorConnected);
        Assert.False(room.PartnerConnected);
        Assert.Equal(closedAt, room.ClosedAtUtc);
        Assert.Throws<InvalidOperationException>(
            () => room.SetConnected(room.CreatorId, true));
        Assert.False(room.Join(room.PartnerId, PartnerKey, closedAt));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(255)]
    [InlineData(257)]
    public void Create_RejectsWrongPublicKeyLength(int length)
    {
        Assert.Throws<ArgumentException>(
            () => Room.Create(
                Guid.NewGuid(),
                Guid.NewGuid(),
                new byte[length],
                RoomAlgorithm.Rc5,
                RoomCipherMode.Ecb,
                RoomPadding.Zeros,
                DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Create_RejectsZeroPublicKeyAndSameUsers()
    {
        Guid creator = Guid.NewGuid();

        Assert.Throws<ArgumentException>(
            () => Room.Create(
                creator,
                Guid.NewGuid(),
                new byte[Room.PublicKeySizeBytes],
                RoomAlgorithm.Rc5,
                RoomCipherMode.Ecb,
                RoomPadding.Zeros,
                DateTimeOffset.UtcNow));
        Assert.Throws<ArgumentException>(
            () => Room.Create(
                creator,
                creator,
                CreatorKey,
                RoomAlgorithm.Rc5,
                RoomCipherMode.Ecb,
                RoomPadding.Zeros,
                DateTimeOffset.UtcNow));
    }

    [Theory]
    [InlineData(8, 12)]
    [InlineData(64, 12)]
    [InlineData(16, 0)]
    [InlineData(16, 256)]
    public void Create_RejectsUnsupportedRc5KeyOrRounds(
        int keySizeBytes,
        int rounds)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Room.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            CreatorKey,
            RoomAlgorithm.Rc5,
            RoomCipherMode.Cbc,
            RoomPadding.Pkcs7,
            DateTimeOffset.UtcNow,
            keySizeBytes,
            rounds));
    }

    [Fact]
    public void Create_AcceptsSupportedKeySizesAndRounds()
    {
        foreach (int keySize in new[] { 16, 24, 32 })
        {
            Room rc5 = Room.Create(
                Guid.NewGuid(),
                Guid.NewGuid(),
                CreatorKey,
                RoomAlgorithm.Rc5,
                RoomCipherMode.Cbc,
                RoomPadding.Pkcs7,
                DateTimeOffset.UtcNow,
                keySize,
                rounds: 1);
            Assert.Equal(keySize, rc5.KeySizeBytes);
            Assert.Equal(1, rc5.Rounds);

            Room magenta = Room.Create(
                Guid.NewGuid(),
                Guid.NewGuid(),
                CreatorKey,
                RoomAlgorithm.Magenta,
                RoomCipherMode.Ctr,
                RoomPadding.Iso10126,
                DateTimeOffset.UtcNow,
                keySize,
                rounds: null);
            Assert.Equal(keySize, magenta.KeySizeBytes);
            Assert.Null(magenta.Rounds);
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => Room.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            CreatorKey,
            RoomAlgorithm.Magenta,
            RoomCipherMode.Cbc,
            RoomPadding.Pkcs7,
            DateTimeOffset.UtcNow,
            16,
            rounds: 8));
    }

    private static Room CreateRoom()
    {
        return Room.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            CreatorKey,
            RoomAlgorithm.Magenta,
            RoomCipherMode.RandomDelta,
            RoomPadding.Iso10126,
            DateTimeOffset.UtcNow);
    }

    private static byte[] CreateKey(byte value)
    {
        return Enumerable.Repeat(value, Room.PublicKeySizeBytes).ToArray();
    }
}
