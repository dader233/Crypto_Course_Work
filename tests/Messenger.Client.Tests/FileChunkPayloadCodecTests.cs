using System.Text;
using Messenger.Contracts.Delivery;

namespace Messenger.Client.Tests;

public sealed class FileChunkPayloadCodecTests
{
    [Fact]
    public void SerializeAndDeserialize_PreserveMetadataAndData()
    {
        var payload = new FileChunkPayload(
            "1",
            "fileChunk",
            Guid.NewGuid(),
            "photo.png",
            "image/png",
            FileChunkFormat.PlaintextChunkSizeBytes * 2L,
            1,
            2,
            FileChunkFormat.PlaintextChunkSizeBytes,
            Enumerable.Repeat((byte)0x5A, FileChunkFormat.PlaintextChunkSizeBytes)
                .ToArray());

        byte[] serialized = FileChunkPayloadCodec.Serialize(payload);
        FileChunkPayload decoded = FileChunkPayloadCodec.Deserialize(serialized);

        Assert.Equal(payload.TransferId, decoded.TransferId);
        Assert.Equal(payload.FileName, decoded.FileName);
        Assert.Equal(payload.ContentType, decoded.ContentType);
        Assert.Equal(payload.OriginalSize, decoded.OriginalSize);
        Assert.Equal(payload.FragmentIndex, decoded.FragmentIndex);
        Assert.Equal(payload.FragmentCount, decoded.FragmentCount);
        Assert.Equal(payload.Data, decoded.Data);
    }

    [Theory]
    [InlineData("../file.txt")]
    [InlineData("folder/file.txt")]
    public void Serialize_RejectsPathInFileName(string fileName)
    {
        FileChunkPayload payload = ValidPayload() with { FileName = fileName };

        Assert.Throws<InvalidDataException>(
            () => FileChunkPayloadCodec.Serialize(payload));
    }

    [Fact]
    public void Serialize_RejectsIncorrectFragmentLengthAndRange()
    {
        Assert.Throws<InvalidDataException>(() =>
            FileChunkPayloadCodec.Serialize(ValidPayload() with
            {
                FragmentIndex = 0,
                FragmentCount = 2,
                Data = new byte[10],
                OriginalChunkLength = 10
            }));
        Assert.Throws<InvalidDataException>(() =>
            FileChunkPayloadCodec.Serialize(ValidPayload() with
            {
                FragmentIndex = 2,
                FragmentCount = 2
            }));
        Assert.Throws<InvalidDataException>(() =>
            FileChunkPayloadCodec.Serialize(ValidPayload() with
            {
                OriginalChunkLength = 3
            }));
    }

    [Theory]
    [InlineData(100L, 1, 0, 10)]
    [InlineData(100L, 2, 1, 100)]
    [InlineData(70_000L, 1, 0, 70_000)]
    public void Serialize_RejectsInconsistentOriginalSizeAndCount(
        long originalSize,
        int fragmentCount,
        int fragmentIndex,
        int dataLength)
    {
        FileChunkPayload payload = ValidPayload() with
        {
            OriginalSize = originalSize,
            FragmentCount = fragmentCount,
            FragmentIndex = fragmentIndex,
            OriginalChunkLength = dataLength,
            Data = new byte[dataLength]
        };

        Assert.Throws<InvalidDataException>(
            () => FileChunkPayloadCodec.Serialize(payload));
    }

    [Fact]
    public void Deserialize_RejectsInvalidJsonAndWrongKind()
    {
        Assert.Throws<InvalidDataException>(() =>
            FileChunkPayloadCodec.Deserialize(Encoding.UTF8.GetBytes("{broken")));
        Assert.Throws<InvalidDataException>(() =>
            FileChunkPayloadCodec.Deserialize(Encoding.UTF8.GetBytes(
                "{\"version\":\"1\",\"kind\":\"text\"}")));
    }

    private static FileChunkPayload ValidPayload()
    {
        return new FileChunkPayload(
            "1",
            "fileChunk",
            Guid.NewGuid(),
            "file.pdf",
            "application/pdf",
            10,
            0,
            1,
            10,
            [1, 2, 3, 4, 5, 6, 7, 8, 9, 10]);
    }
}
