using System.Text.Json;

namespace Messenger.Contracts.Delivery;

public static class FileChunkFormat
{
    public const int PlaintextChunkSizeBytes = 64 * 1024;
    public const int MaximumFragmentCount = 1_000_000;
    public const long MaximumOriginalSizeBytes = 256L * 1024 * 1024;
}

public sealed record FileChunkPayload(
    string Version,
    string Kind,
    Guid TransferId,
    string FileName,
    string ContentType,
    long OriginalSize,
    int FragmentIndex,
    int FragmentCount,
    int OriginalChunkLength,
    byte[] Data);

public static class FileChunkPayloadCodec
{
    private const string VersionValue = "1";
    private const string KindValue = "fileChunk";

    public static byte[] Serialize(FileChunkPayload payload)
    {
        Validate(payload);
        return JsonSerializer.SerializeToUtf8Bytes(payload, DeliveryJson.Options);
    }

    public static FileChunkPayload Deserialize(ReadOnlySpan<byte> payload)
    {
        FileChunkPayload? value;
        try
        {
            value = JsonSerializer.Deserialize<FileChunkPayload>(
                payload,
                DeliveryJson.Options);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                "Повреждён конверт фрагмента файла.",
                exception);
        }

        if (value is null)
        {
            throw new InvalidDataException(
                "Конверт фрагмента файла отсутствует.");
        }

        Validate(value);
        return value;
    }

    public static void Validate(FileChunkPayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (payload.Version != VersionValue
            || payload.Kind != KindValue
            || payload.TransferId == Guid.Empty
            || string.IsNullOrWhiteSpace(payload.FileName)
            || payload.FileName != Path.GetFileName(payload.FileName)
            || string.IsNullOrWhiteSpace(payload.ContentType)
            || payload.OriginalSize < 0
            || payload.OriginalSize > FileChunkFormat.MaximumOriginalSizeBytes
            || payload.FragmentCount is < 1 or > FileChunkFormat.MaximumFragmentCount
            || payload.FragmentIndex < 0
            || payload.FragmentIndex >= payload.FragmentCount
            || payload.Data is null
            || payload.OriginalChunkLength != payload.Data.Length)
        {
            throw new InvalidDataException(
                "Фрагмент файла имеет некорректные метаданные или размер.");
        }

        long expectedCount = Math.Max(
            1,
            (payload.OriginalSize + FileChunkFormat.PlaintextChunkSizeBytes - 1)
                / FileChunkFormat.PlaintextChunkSizeBytes);
        long expectedLength = payload.FragmentIndex == payload.FragmentCount - 1
            ? payload.OriginalSize
                - (long)(payload.FragmentCount - 1)
                    * FileChunkFormat.PlaintextChunkSizeBytes
            : FileChunkFormat.PlaintextChunkSizeBytes;
        if (payload.FragmentCount != expectedCount
            || payload.Data.Length != expectedLength)
        {
            throw new InvalidDataException(
                "Число фрагментов или длина последнего фрагмента не соответствуют размеру файла.");
        }
    }
}
