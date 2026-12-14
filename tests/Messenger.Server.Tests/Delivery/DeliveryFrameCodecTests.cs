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
