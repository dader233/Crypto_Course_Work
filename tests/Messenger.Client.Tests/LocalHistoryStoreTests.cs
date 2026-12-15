using System.Security.Cryptography;
using Messenger.Client.LocalStorage;
using Messenger.Client.Services;
using Messenger.Contracts.Delivery;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Messenger.Client.Tests;

public sealed class LocalHistoryStoreTests
{
    [Fact]
    public async Task TextMessage_IsStoredOnceAndSurvivesReopen()
    {
        string directory = CreateTempDirectory();
        string databasePath = Path.Combine(directory, "history.db");
        Guid roomId = Guid.NewGuid();
        Guid senderId = Guid.NewGuid();
        Guid recipientId = Guid.NewGuid();
        var envelope = TextEnvelope(roomId, senderId, recipientId);
        try
        {
            await using (var store = new LocalHistoryStore(databasePath))
            {
                await store.InitializeAsync();
                IncomingChunkResult first =
                    await store.StoreIncomingTextAsync(envelope, "Привет");
                IncomingChunkResult duplicate =
                    await store.StoreIncomingTextAsync(envelope, "Привет");

                Assert.Equal(IncomingChunkStatus.Completed, first.Status);
                Assert.Equal("Привет", first.Message?.Text);
                Assert.False(first.Message?.IsOutgoing);
                Assert.Equal(IncomingChunkStatus.Duplicate, duplicate.Status);
                Assert.Null(duplicate.Message);
            }

            await using (var reopened = new LocalHistoryStore(databasePath))
            {
                await reopened.InitializeAsync();
                IncomingChunkResult duplicate =
                    await reopened.StoreIncomingTextAsync(envelope, "Привет");
                IReadOnlyList<LocalMessageRecord> history =
                    await reopened.GetRoomMessagesAsync(roomId);

                Assert.Equal(IncomingChunkStatus.Duplicate, duplicate.Status);
                Assert.Equal("Привет", Assert.Single(history).Text);
            }
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    [Fact]
    public async Task OutgoingAndIncomingText_AreReturnedInChronologicalOrder()
    {
        string directory = CreateTempDirectory();
        Guid roomId = Guid.NewGuid();
        Guid userId = Guid.NewGuid();
        try
        {
            await using var store = new LocalHistoryStore(
                Path.Combine(directory, "history.db"));
            await store.InitializeAsync();
            await store.StoreOutgoingTextAsync(
                Guid.NewGuid(),
                roomId,
                userId,
                "first");
            await store.StoreIncomingTextAsync(
                TextEnvelope(roomId, Guid.NewGuid(), userId),
                "second");

            IReadOnlyList<LocalMessageRecord> history =
                await store.GetRoomMessagesAsync(roomId);

            Assert.Equal(["first", "second"], history.Select(item => item.Text));
            Assert.True(history[0].IsOutgoing);
            Assert.False(history[1].IsOutgoing);
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    [Fact]
    public async Task FileChunks_AreAssembledIdempotentlyAndMetadataIsChecked()
    {
        string directory = CreateTempDirectory();
        Guid roomId = Guid.NewGuid();
        Guid senderId = Guid.NewGuid();
        Guid recipientId = Guid.NewGuid();
        Guid transferId = Guid.NewGuid();
        byte[] first = Enumerable.Range(0, FileChunkFormat.PlaintextChunkSizeBytes)
            .Select(value => (byte)(value % 251))
            .ToArray();
        byte[] second = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10];
        long originalSize = first.Length + second.Length;
        try
        {
            await using var store = new LocalHistoryStore(
                Path.Combine(directory, "history.db"));
            await store.InitializeAsync();
            FileChunkPayload payload0 = Payload(
                transferId,
                first,
                0,
                2,
                originalSize,
                "file.bin");
            FileChunkPayload payload1 = Payload(
                transferId,
                second,
                1,
                2,
                originalSize,
                "file.bin");
            EncryptedEnvelope envelope1 = FileEnvelope(
                roomId,
                senderId,
                recipientId,
                transferId,
                1,
                2);

            IncomingChunkResult progress =
                await store.StoreIncomingFileChunkAsync(envelope1, payload1);
            IncomingChunkResult duplicate =
                await store.StoreIncomingFileChunkAsync(envelope1, payload1);
            Assert.Equal(IncomingChunkStatus.Progress, progress.Status);
            Assert.Equal(1, progress.ReceivedChunks);
            Assert.Equal(2, progress.TotalChunks);
            Assert.Equal(IncomingChunkStatus.Duplicate, duplicate.Status);

            EncryptedEnvelope envelope0 = FileEnvelope(
                roomId,
                senderId,
                recipientId,
                transferId,
                0,
                2);
            IncomingChunkResult completed =
                await store.StoreIncomingFileChunkAsync(envelope0, payload0);
            Assert.Equal(IncomingChunkStatus.Completed, completed.Status);
            LocalMessageRecord message = Assert.IsType<LocalMessageRecord>(
                completed.Message);
            Assert.Equal("file.bin", message.FileName);
            Assert.Equal("application/octet-stream", message.ContentType);
            Assert.Equal(originalSize, message.FileSize);
            Assert.Equal(transferId, message.Id);
            Assert.Equal(
                first.Concat(second).ToArray(),
                await File.ReadAllBytesAsync(message.LocalPath!));

            IncomingChunkResult duplicateCompleted =
                await store.StoreIncomingFileChunkAsync(envelope0, payload0);
            Assert.Equal(IncomingChunkStatus.Duplicate, duplicateCompleted.Status);
            Assert.Single(await store.GetRoomMessagesAsync(roomId));

            FileChunkPayload conflicting = payload1 with
            {
                FileName = "other.bin"
            };
            EncryptedEnvelope conflictingEnvelope = envelope1 with
            {
                MessageId = Guid.NewGuid()
            };
            await Assert.ThrowsAsync<InvalidDataException>(
                () => store.StoreIncomingFileChunkAsync(
                    conflictingEnvelope,
                    conflicting));
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    [Fact]
    public async Task OutgoingFile_IsStoredAsHistoryMetadata()
    {
        string directory = CreateTempDirectory();
        Guid roomId = Guid.NewGuid();
        Guid userId = Guid.NewGuid();
        Guid transferId = Guid.NewGuid();
        try
        {
            await using var store = new LocalHistoryStore(
                Path.Combine(directory, "history.db"));
            await store.InitializeAsync();
            var result = new FileTransferResult(
                transferId,
                "photo.png",
                "image/png",
                12345,
                1);

            LocalMessageRecord record = await store.StoreOutgoingFileAsync(
                transferId,
                roomId,
                userId,
                result,
                @"C:\source\photo.png");

            Assert.True(record.IsOutgoing);
            Assert.Equal(LocalMessageKind.File, record.Kind);
            Assert.Equal("photo.png", record.FileName);
            Assert.Equal(12345, record.FileSize);
            Assert.Single(await store.GetRoomMessagesAsync(roomId));
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    [Fact]
    public async Task HighFragmentIndex_WritesAtLongOffset()
    {
        string directory = CreateTempDirectory();
        Guid roomId = Guid.NewGuid();
        Guid senderId = Guid.NewGuid();
        Guid recipientId = Guid.NewGuid();
        Guid transferId = Guid.NewGuid();
        const int fragmentIndex = 4_000;
        const int fragmentCount = fragmentIndex + 1;
        long originalSize =
            (long)fragmentCount * FileChunkFormat.PlaintextChunkSizeBytes;
        byte[] data = Enumerable.Repeat(
                (byte)0x5A,
                FileChunkFormat.PlaintextChunkSizeBytes)
            .ToArray();
        try
        {
            await using var store = new LocalHistoryStore(
                Path.Combine(directory, "history.db"));
            await store.InitializeAsync();
            IncomingChunkResult result = await store.StoreIncomingFileChunkAsync(
                FileEnvelope(
                    roomId,
                    senderId,
                    recipientId,
                    transferId,
                    fragmentIndex,
                    fragmentCount),
                Payload(
                    transferId,
                    data,
                    fragmentIndex,
                    fragmentCount,
                    originalSize,
                    "large.bin"));

            Assert.Equal(IncomingChunkStatus.Progress, result.Status);
            string stagingPath = Path.Combine(
                directory,
                "incoming",
                $"{transferId:N}.bin");
            await using var stream = new FileStream(
                stagingPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite);
            Assert.Equal(originalSize, stream.Length);
            stream.Position = (long)fragmentIndex
                * FileChunkFormat.PlaintextChunkSizeBytes;
            Assert.Equal(0x5A, stream.ReadByte());
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    [Fact]
    public async Task StaleIncompleteTransfer_IsRemovedOnReopen()
    {
        string directory = CreateTempDirectory();
        string databasePath = Path.Combine(directory, "history.db");
        Guid roomId = Guid.NewGuid();
        Guid senderId = Guid.NewGuid();
        Guid recipientId = Guid.NewGuid();
        Guid transferId = Guid.NewGuid();
        byte[] data = new byte[32];
        try
        {
            await using (var store = new LocalHistoryStore(databasePath))
            {
                await store.InitializeAsync();
                await store.StoreIncomingFileChunkAsync(
                    FileEnvelope(
                        roomId,
                        senderId,
                        recipientId,
                        transferId,
                        0,
                        2),
                    Payload(
                        transferId,
                        data,
                        0,
                        2,
                        FileChunkFormat.PlaintextChunkSizeBytes + data.Length,
                        "partial.bin"));
            }

            await using (var connection = new SqliteConnection(
                $"Data Source={databasePath};Pooling=False"))
            {
                await connection.OpenAsync();
                await using SqliteCommand command = connection.CreateCommand();
                command.CommandText =
                    "UPDATE transfers SET created_at_unix_ms = 0;";
                await command.ExecuteNonQueryAsync();
            }

            await using (var reopened = new LocalHistoryStore(databasePath))
            {
                await reopened.InitializeAsync();
            }

            Assert.False(File.Exists(Path.Combine(
                directory,
                "incoming",
                $"{transferId:N}.bin")));
            await using var verify = new SqliteConnection(
                $"Data Source={databasePath};Pooling=False");
            await verify.OpenAsync();
            await using SqliteCommand count = verify.CreateCommand();
            count.CommandText = "SELECT COUNT(*) FROM transfers;";
            Assert.Equal(0L, await count.ExecuteScalarAsync());
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    [Fact]
    public async Task Initialize_AppliesEfMigrationHistory()
    {
        string directory = CreateTempDirectory();
        string databasePath = Path.Combine(directory, "history.db");
        try
        {
            await using var store = new LocalHistoryStore(databasePath);
            await store.InitializeAsync();

            await using var connection = new SqliteConnection(
                $"Data Source={databasePath};Pooling=False");
            await connection.OpenAsync();
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText =
                "SELECT COUNT(*) FROM \"__EFMigrationsHistory\";";

            Assert.Equal(1L, await command.ExecuteScalarAsync());
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    [Fact]
    public async Task Initialize_BaselinesDatabaseCreatedBeforeMigrations()
    {
        string directory = CreateTempDirectory();
        string databasePath = Path.Combine(directory, "history.db");
        try
        {
            var options = new DbContextOptionsBuilder<LocalHistoryDbContext>()
                .UseSqlite($"Data Source={databasePath};Pooling=False")
                .Options;
            await using (var legacy = new LocalHistoryDbContext(options))
            {
                await legacy.Database.EnsureCreatedAsync();
            }

            await using var store = new LocalHistoryStore(databasePath);
            await store.InitializeAsync();
            await using var connection = new SqliteConnection(
                $"Data Source={databasePath};Pooling=False");
            await connection.OpenAsync();
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText =
                "SELECT COUNT(*) FROM \"__EFMigrationsHistory\";";

            Assert.Equal(1L, await command.ExecuteScalarAsync());
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    [Fact]
    public async Task OversizedIncomingFile_IsRejectedWithoutStaging()
    {
        string directory = CreateTempDirectory();
        Guid roomId = Guid.NewGuid();
        Guid senderId = Guid.NewGuid();
        Guid recipientId = Guid.NewGuid();
        Guid transferId = Guid.NewGuid();
        try
        {
            await using var store = new LocalHistoryStore(
                Path.Combine(directory, "history.db"));
            await store.InitializeAsync();
            FileChunkPayload payload = Payload(
                transferId,
                [1],
                0,
                1,
                FileChunkFormat.MaximumOriginalSizeBytes + 1,
                "too-large.bin");

            await Assert.ThrowsAsync<InvalidDataException>(
                () => store.StoreIncomingFileChunkAsync(
                    FileEnvelope(
                        roomId,
                        senderId,
                        recipientId,
                        transferId,
                        0,
                        1),
                    payload));

            Assert.False(File.Exists(Path.Combine(
                directory,
                "incoming",
                $"{transferId:N}.bin")));
            Assert.Empty(await store.GetRoomMessagesAsync(roomId));
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    [Fact]
    public async Task DiscardIncompleteTransfer_RemovesDatabaseAndStagingFile()
    {
        string directory = CreateTempDirectory();
        Guid roomId = Guid.NewGuid();
        Guid senderId = Guid.NewGuid();
        Guid recipientId = Guid.NewGuid();
        Guid transferId = Guid.NewGuid();
        byte[] data = new byte[32];
        try
        {
            await using var store = new LocalHistoryStore(
                Path.Combine(directory, "history.db"));
            await store.InitializeAsync();
            EncryptedEnvelope envelope = FileEnvelope(
                roomId,
                senderId,
                recipientId,
                transferId,
                0,
                2);
            await store.StoreIncomingFileChunkAsync(
                envelope,
                Payload(
                    transferId,
                    data,
                    0,
                    2,
                    FileChunkFormat.PlaintextChunkSizeBytes + data.Length,
                    "partial.bin"));
            string stagingPath = Path.Combine(
                directory,
                "incoming",
                $"{transferId:N}.bin");
            Assert.True(File.Exists(stagingPath));

            Assert.True(await store.DiscardIncompleteTransferAsync(
                transferId));

            Assert.False(File.Exists(stagingPath));
            IncomingChunkResult retried =
                await store.StoreIncomingFileChunkAsync(
                    envelope,
                    Payload(
                        transferId,
                        data,
                        0,
                        2,
                        FileChunkFormat.PlaintextChunkSizeBytes + data.Length,
                        "partial.bin"));
            Assert.Equal(IncomingChunkStatus.Progress, retried.Status);
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    private static EncryptedEnvelope TextEnvelope(
        Guid roomId,
        Guid senderId,
        Guid recipientId)
    {
        return new EncryptedEnvelope(
            "1",
            Guid.NewGuid(),
            roomId,
            senderId,
            recipientId,
            EncryptedPayloadKind.Text,
            null,
            0,
            1,
            new byte[8],
            null,
            [1]);
    }

    private static EncryptedEnvelope FileEnvelope(
        Guid roomId,
        Guid senderId,
        Guid recipientId,
        Guid transferId,
        int index,
        int count)
    {
        return new EncryptedEnvelope(
            "1",
            Guid.NewGuid(),
            roomId,
            senderId,
            recipientId,
            EncryptedPayloadKind.FileChunk,
            transferId,
            index,
            count,
            new byte[8],
            null,
            [1]);
    }

    private static FileChunkPayload Payload(
        Guid transferId,
        byte[] data,
        int index,
        int count,
        long originalSize,
        string fileName)
    {
        return new FileChunkPayload(
            "1",
            "fileChunk",
            transferId,
            fileName,
            "application/octet-stream",
            originalSize,
            index,
            count,
            data.Length,
            data);
    }

    private static string CreateTempDirectory()
    {
        string path = Path.Combine(
            Path.GetTempPath(),
            $"messenger-history-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteTempDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }
}
