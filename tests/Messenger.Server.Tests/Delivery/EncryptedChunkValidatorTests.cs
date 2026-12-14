using Messenger.Contracts.Delivery;
using Messenger.Contracts.Rooms;
using Messenger.Server.Delivery;
using Messenger.Server.Rooms;

namespace Messenger.Server.Tests.Delivery;

public sealed class EncryptedChunkValidatorTests
{
    [Fact]
    public void TryValidate_AcceptsValidEncryptedText()
    {
        Room room = CreateRoom(RoomAlgorithm.Rc5, RoomCipherMode.Cbc, RoomPadding.Pkcs7);
        var request = CreateRequest(
            EncryptedPayloadKind.Text,
            ciphertextLength: 16,
            ivLength: 8);

        bool valid = EncryptedChunkValidator.TryValidate(request, room, out string error);

        Assert.True(valid, error);
    }

    [Fact]
    public void TryValidate_AcceptsValidFileChunkForMagentaCounterMode()
    {
        Room room = CreateRoom(RoomAlgorithm.Magenta, RoomCipherMode.Ctr, RoomPadding.Iso10126);
        var request = CreateRequest(
            EncryptedPayloadKind.FileChunk,
            ciphertextLength: 32,
            ivLength: 16);

        Assert.True(EncryptedChunkValidator.TryValidate(request, room, out _));
    }

    [Fact]
    public void TryValidate_RequiresNonZeroDeltaForRandomDelta()
    {
        Room room = CreateRoom(RoomAlgorithm.Rc5, RoomCipherMode.RandomDelta, RoomPadding.Zeros);
        var request = CreateRequest(
            EncryptedPayloadKind.Text,
            ciphertextLength: 8,
            ivLength: 8);

        Assert.False(EncryptedChunkValidator.TryValidate(request, room, out _));
        Assert.True(EncryptedChunkValidator.TryValidate(
            request with { Delta = [0, 0, 0, 0, 0, 0, 0, 1] },
            room,
            out _));
    }

    [Fact]
    public void TryValidate_RejectsIvAndDeltaForEcb()
    {
        Room room = CreateRoom(RoomAlgorithm.Rc5, RoomCipherMode.Ecb, RoomPadding.Pkcs7);

        Assert.False(EncryptedChunkValidator.TryValidate(
            CreateRequest(EncryptedPayloadKind.Text, 16, ivLength: 8),
            room,
            out _));
        Assert.True(EncryptedChunkValidator.TryValidate(
            CreateRequest(EncryptedPayloadKind.Text, 16, ivLength: 0),
            room,
            out _));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(15)]
    public void TryValidate_RejectsWrongIvLength(int ivLength)
    {
        Room room = CreateRoom(RoomAlgorithm.Rc5, RoomCipherMode.Cbc, RoomPadding.Pkcs7);

        Assert.False(EncryptedChunkValidator.TryValidate(
            CreateRequest(EncryptedPayloadKind.Text, 16, ivLength),
            room,
            out _));
    }

    [Fact]
    public void TryValidate_RejectsOversizedOrEmptyCiphertext()
    {
        Room room = CreateRoom(RoomAlgorithm.Magenta, RoomCipherMode.Cbc, RoomPadding.Pkcs7);

        Assert.False(EncryptedChunkValidator.TryValidate(
            CreateRequest(
                EncryptedPayloadKind.Text,
                EncryptedChunkValidator.MaximumCiphertextBytes + 16,
                16),
            room,
            out _));
        Assert.False(EncryptedChunkValidator.TryValidate(
            CreateRequest(EncryptedPayloadKind.Text, 0, 16),
            room,
            out _));
    }

    [Fact]
    public void TryValidate_RejectsInconsistentFragmentMetadata()
    {
        Room room = CreateRoom(RoomAlgorithm.Rc5, RoomCipherMode.Cbc, RoomPadding.Pkcs7);
        PublishEncryptedChunkRequest text = CreateRequest(
            EncryptedPayloadKind.Text,
            16,
            8) with
        { FragmentIndex = 1 };
        PublishEncryptedChunkRequest file = CreateRequest(
            EncryptedPayloadKind.FileChunk,
            16,
            8) with
        { TransferId = null };

        Assert.False(EncryptedChunkValidator.TryValidate(text, room, out _));
        Assert.False(EncryptedChunkValidator.TryValidate(file, room, out _));
    }

    private static PublishEncryptedChunkRequest CreateRequest(
        EncryptedPayloadKind kind,
        int ciphertextLength,
        int ivLength)
    {
        bool file = kind == EncryptedPayloadKind.FileChunk;
        return new PublishEncryptedChunkRequest(
            Guid.NewGuid(),
            kind,
            file ? Guid.NewGuid() : null,
            file ? 1 : 0,
            file ? 3 : 1,
            Enumerable.Repeat((byte)0x11, ivLength).ToArray(),
            null,
            Enumerable.Repeat((byte)0x33, ciphertextLength).ToArray());
    }

    private static Room CreateRoom(
        RoomAlgorithm algorithm,
        RoomCipherMode mode,
        RoomPadding padding)
    {
        return Room.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Enumerable.Repeat((byte)0x20, Room.PublicKeySizeBytes).ToArray(),
            algorithm,
            mode,
            padding,
            DateTimeOffset.UtcNow);
    }
}
