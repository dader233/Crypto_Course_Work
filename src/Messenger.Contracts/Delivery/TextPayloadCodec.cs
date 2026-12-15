using System.Text.Json;

namespace Messenger.Contracts.Delivery;

public sealed record TextPayload(string Version, string Kind, string Text);

public static class TextPayloadCodec
{
    private const string VersionValue = "1";
    private const string KindValue = "text";

    public static byte[] Serialize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return JsonSerializer.SerializeToUtf8Bytes(
            new TextPayload(VersionValue, KindValue, text),
            DeliveryJson.Options);
    }

    public static string Deserialize(ReadOnlySpan<byte> payload)
    {
        TextPayload? value;
        try
        {
            value = JsonSerializer.Deserialize<TextPayload>(
                payload,
                DeliveryJson.Options);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                "Повреждён текстовый конверт сообщения.",
                exception);
        }

        if (value is null
            || value.Version != VersionValue
            || value.Kind != KindValue
            || value.Text is null)
        {
            throw new InvalidDataException(
                "Текстовый конверт сообщения имеет неверный формат.");
        }

        return value.Text;
    }
}
