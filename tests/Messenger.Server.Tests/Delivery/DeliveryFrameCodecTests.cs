using System.Text;
using System.Text.Json;
using Messenger.Contracts.Delivery;

namespace Messenger.Server.Tests.Delivery;

public sealed class DeliveryFrameCodecTests
{
    [Fact]
    public void TryReadEnvelope_AcceptsPublishedEncryptedEnvelope()
    {
        EncryptedEnvelope envelope = CreateEnvelope();
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(
            envelope,
            DeliveryJson.Options);

        bool valid = DeliveryFrameCodec.TryReadEnvelope(
            payload,
            out EncryptedEnvelope? decoded,
            out string error);

        Assert.True(valid, error);
        Assert.Equal(envelope.MessageId, decoded!.MessageId);
        Assert.Equal(EncryptedPayloadKind.Text, decoded.Kind);
        Assert.Contains("\"kind\":\"text\"", Encoding.UTF8.GetString(payload));
    }

    [Fact]
    public void TryReadEnvelope_RejectsMalformedOrOversizedPayload()
    {
        byte[] invalidJson = Encoding.UTF8.GetBytes("{not-json");
        byte[] oversized =
            new byte[DeliveryFrameCodec.MaximumDeliveryFrameBytes + 1];

        Assert.False(DeliveryFrameCodec.TryReadEnvelope(
            invalidJson,
            out _,
            out _));
        Assert.False(DeliveryFrameCodec.TryReadEnvelope(
            oversized,
            out _,
            out _));
    }

    [Fact]
    public void TryReadAck_AcceptsOnlyMatchingAckFrame()
    {
        var ack = new DeliveryAck(
            Guid.NewGuid(),
            Guid.NewGuid(),
            FragmentIndex: 3);
        byte[] payload = DeliveryFrameCodec.SerializeAck(ack);

        bool valid = DeliveryFrameCodec.TryReadAck(
            payload,
            out DeliveryAck? decoded,
            out string error);

        Assert.True(valid, error);
        Assert.Equal(ack, decoded);
        Assert.False(DeliveryFrameCodec.TryReadAck(
            DeliveryFrameCodec.SerializeDelivery(CreateEnvelope()),
            out _,
            out _));
    }

    [Fact]
    public void TryReadDelivery_AcceptsServerDeliveryFrame()
    {
        EncryptedEnvelope envelope = CreateEnvelope();
        byte[] payload = DeliveryFrameCodec.SerializeDelivery(envelope);

        bool valid = DeliveryFrameCodec.TryReadDelivery(
            payload,
            out EncryptedEnvelope? decoded,
            out string error);

        Assert.True(valid, error);
        Assert.Equal(envelope.MessageId, decoded?.MessageId);
        Assert.Equal(envelope.Ciphertext, decoded?.Ciphertext);
    }

    [Fact]
    public void ReadyFrame_RoundTripsAndRejectsDuplicateRooms()
    {
        Guid[] roomIds = [Guid.NewGuid(), Guid.NewGuid()];
        byte[] payload = DeliveryFrameCodec.SerializeReady(roomIds);

        bool valid = DeliveryFrameCodec.TryReadReady(
            payload,
            out DeliveryReady? ready,
            out string error);

        Assert.True(valid, error);
        Assert.Equal(roomIds, ready?.RoomIds);
        Assert.Throws<ArgumentException>(
            () => DeliveryFrameCodec.SerializeReady(
                [roomIds[0], roomIds[0]]));
    }

    [Fact]
    public void RejectFrame_RoundTripsAndIsNotAcceptedAsAck()
    {
        var rejection = new DeliveryReject(
            Guid.NewGuid(),
            Guid.NewGuid(),
            FragmentIndex: 4);
        byte[] payload = DeliveryFrameCodec.SerializeReject(rejection);

        bool valid = DeliveryFrameCodec.TryReadReject(
            payload,
            out DeliveryReject? decoded,
            out string error);

        Assert.True(valid, error);
        Assert.Equal(rejection, decoded);
        Assert.False(DeliveryFrameCodec.TryReadAck(
            payload,
            out _,
            out _));
    }

    [Fact]
    public void TryReadDelivery_RejectsInvalidChunkShape()
    {
        EncryptedEnvelope valid = CreateEnvelope();
        EncryptedEnvelope invalidText = valid with
        {
            FragmentIndex = -1
        };
        EncryptedEnvelope invalidFile = valid with
        {
            Kind = EncryptedPayloadKind.FileChunk,
            TransferId = null,
            FragmentCount = 2
        };

        Assert.False(DeliveryFrameCodec.TryReadDelivery(
            DeliveryFrameCodec.SerializeDelivery(invalidText),
            out _,
            out _));
        Assert.False(DeliveryFrameCodec.TryReadDelivery(
            DeliveryFrameCodec.SerializeDelivery(invalidFile),
            out _,
            out _));
    }

    [Fact]
    public void ReadyFrame_MaximumCountFitsControlFrameLimit()
    {
        Guid[] maximum = Enumerable.Range(1, DeliveryFrameCodec.MaximumReadyRoomCount)
            .Select(value => new Guid(
                value,
                0,
                0,
                new byte[8]))
            .ToArray();
        byte[] payload = DeliveryFrameCodec.SerializeReady(maximum);

        Assert.True(payload.Length <= DeliveryFrameCodec.MaximumControlFrameBytes);
        Assert.True(DeliveryFrameCodec.TryReadReady(payload, out _, out _));
        Assert.Throws<ArgumentException>(
            () => DeliveryFrameCodec.SerializeReady(
                maximum.Append(Guid.NewGuid()).ToArray()));
    }

    private static EncryptedEnvelope CreateEnvelope()
    {
        return new EncryptedEnvelope(
            "1",
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            EncryptedPayloadKind.Text,
            null,
            0,
            1,
            Enumerable.Repeat((byte)0x11, 8).ToArray(),
            null,
            Enumerable.Repeat((byte)0x22, 16).ToArray());
    }
}
