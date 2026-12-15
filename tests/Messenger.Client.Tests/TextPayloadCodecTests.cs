using System.Text;
using Messenger.Contracts.Delivery;

namespace Messenger.Client.Tests;

public sealed class TextPayloadCodecTests
{
    [Fact]
    public void SerializeAndDeserialize_PreserveUnicodeNewlinesAndZero()
    {
        const string text = "Привет!\nСтрока 2\0";

        byte[] payload = TextPayloadCodec.Serialize(text);

        Assert.Equal(text, TextPayloadCodec.Deserialize(payload));
        Assert.Contains("\"kind\":\"text\"", Encoding.UTF8.GetString(payload));
    }

    [Theory]
    [InlineData("{broken")]
    [InlineData("{\"version\":\"1\",\"kind\":\"file\",\"text\":\"x\"}")]
    [InlineData("{\"version\":\"2\",\"kind\":\"text\",\"text\":\"x\"}")]
    public void Deserialize_RejectsMalformedOrWrongKind(string json)
    {
        Assert.Throws<InvalidDataException>(() =>
            TextPayloadCodec.Deserialize(Encoding.UTF8.GetBytes(json)));
    }
}
