using System.IO;
using System.Security.Cryptography;
using Messenger.Contracts.Delivery;
using Messenger.Contracts.Rooms;
using Microsoft.Win32.SafeHandles;

namespace Messenger.Client.Services;

public sealed record FileTransferTarget(
    Guid RoomId,
    RoomAlgorithm Algorithm,
    RoomCipherMode Mode,
    RoomPadding Padding,
    int? Rounds);

public sealed record FileTransferProgress(
    int SentChunks,
    int TotalChunks,
    string FileName);

public sealed record FileTransferResult(
    Guid TransferId,
    string FileName,
    string ContentType,
    long OriginalSize,
    int FragmentCount);

public sealed class FileTransferCanceledException(
    int sentChunks,
    int totalChunks)
    : Exception("Отправка файла отменена.")
{
    public int SentChunks { get; } = sentChunks;

    public int TotalChunks { get; } = totalChunks;
}

public sealed class FileTransferFailedException(
    int sentChunks,
    int totalChunks,
    Exception innerException)
    : Exception(
        $"Отправка файла прервана после {sentChunks} из {totalChunks} подтверждённых фрагментов.",
        innerException)
{
    public int SentChunks { get; } = sentChunks;

    public int TotalChunks { get; } = totalChunks;
}

public sealed class FileTransferService(
    IMessengerApiClient api,
    RoomCryptoService crypto)
{
    public const int MaxParallelEncryptions = 4;

    public async Task<FileTransferResult> SendFileAsync(
        string token,
        FileTransferTarget target,
        string filePath,
        IProgress<FileTransferProgress>? progress,
        CancellationToken cancellationToken)
    {
        string fileName = Path.GetFileName(filePath);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw new ArgumentException(
                "Не удалось определить имя выбранного файла.",
                nameof(filePath));
        }

        using SafeFileHandle handle = File.OpenHandle(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        long originalSize = RandomAccess.GetLength(handle);
        int totalChunks = CalculateChunkCount(originalSize);
        string contentType = FileTypeMap.GetContentType(fileName);
        Guid transferId = Guid.NewGuid();
        int sentChunks = 0;
        progress?.Report(new FileTransferProgress(0, totalChunks, fileName));

        try
        {
            for (int batchStart = 0; batchStart < totalChunks;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int batchCount = Math.Min(
                    MaxParallelEncryptions,
                    totalChunks - batchStart);
                Task<PublishEncryptedChunkRequest>[] tasks =
                    new Task<PublishEncryptedChunkRequest>[batchCount];
                for (int offset = 0; offset < batchCount; offset++)
                {
                    int index = batchStart + offset;
                    tasks[offset] = Task.Run(
                        () => PrepareChunkAsync(
                            handle,
                            target,
                            transferId,
                            fileName,
                            contentType,
                            originalSize,
                            index,
                            totalChunks,
                            cancellationToken),
                        cancellationToken);
                }

                PublishEncryptedChunkRequest[] batch =
                    await Task.WhenAll(tasks);
                foreach (PublishEncryptedChunkRequest request in batch)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await api.PublishEncryptedChunkAsync(
                        token,
                        target.RoomId,
                        request,
                        cancellationToken);
                    sentChunks++;
                    progress?.Report(new FileTransferProgress(
                        sentChunks,
                        totalChunks,
                        fileName));
                }

                batchStart += batchCount;
            }

            return new FileTransferResult(
                transferId,
                fileName,
                contentType,
                originalSize,
                totalChunks);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw new FileTransferCanceledException(sentChunks, totalChunks);
        }
        catch (Exception exception) when (sentChunks > 0)
        {
            throw new FileTransferFailedException(
                sentChunks,
                totalChunks,
                exception);
        }
    }

    private async Task<PublishEncryptedChunkRequest> PrepareChunkAsync(
        SafeFileHandle handle,
        FileTransferTarget target,
        Guid transferId,
        string fileName,
        string contentType,
        long originalSize,
        int index,
        int totalChunks,
        CancellationToken cancellationToken)
    {
        long offset = (long)index * FileChunkFormat.PlaintextChunkSizeBytes;
        int length = index == totalChunks - 1
            ? checked((int)(originalSize - offset))
            : FileChunkFormat.PlaintextChunkSizeBytes;
        byte[] data = new byte[length];
        try
        {
            int readTotal = 0;
            while (readTotal < length)
            {
                int read = await RandomAccess.ReadAsync(
                    handle,
                    data.AsMemory(readTotal),
                    offset + readTotal,
                    cancellationToken);
                if (read == 0)
                {
                    throw new EndOfStreamException(
                        "Файл изменился во время чтения.");
                }

                readTotal += read;
            }

            EncryptedPayload encrypted = crypto.EncryptFileChunk(
                target.RoomId,
                target.Algorithm,
                target.Mode,
                target.Padding,
                target.Rounds,
                transferId,
                fileName,
                contentType,
                originalSize,
                index,
                totalChunks,
                data);
            return new PublishEncryptedChunkRequest(
                Guid.NewGuid(),
                EncryptedPayloadKind.FileChunk,
                transferId,
                index,
                totalChunks,
                encrypted.InitializationVector,
                encrypted.Delta,
                encrypted.Ciphertext);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
        }
    }

    private static int CalculateChunkCount(long size)
    {
        if (size < 0)
        {
            throw new InvalidOperationException("Размер файла отрицательный.");
        }

        if (size > FileChunkFormat.MaximumOriginalSizeBytes)
        {
            throw new InvalidOperationException(
                "Файл превышает допустимый размер 256 МБ.");
        }

        long count = Math.Max(
            1,
            (size + FileChunkFormat.PlaintextChunkSizeBytes - 1)
                / FileChunkFormat.PlaintextChunkSizeBytes);
        if (count > FileChunkFormat.MaximumFragmentCount)
        {
            throw new InvalidOperationException(
                "Файл слишком большой для выбранного формата фрагментации.");
        }

        return (int)count;
    }

    private static class FileTypeMap
    {
        private static readonly Dictionary<string, string> Types =
            new(StringComparer.OrdinalIgnoreCase)
            {
                [".png"] = "image/png",
                [".jpg"] = "image/jpeg",
                [".jpeg"] = "image/jpeg",
                [".gif"] = "image/gif",
                [".txt"] = "text/plain",
                [".pdf"] = "application/pdf"
            };

        public static string GetContentType(string fileName)
        {
            string extension = Path.GetExtension(fileName);
            return Types.TryGetValue(extension, out string? contentType)
                ? contentType
                : "application/octet-stream";
        }
    }
}
