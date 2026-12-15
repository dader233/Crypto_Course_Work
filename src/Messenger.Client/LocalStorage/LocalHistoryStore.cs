using System.Data.Common;
using System.IO;
using System.Security.Cryptography;
using Messenger.Client.Services;
using Messenger.Contracts.Delivery;
using Microsoft.EntityFrameworkCore;

namespace Messenger.Client.LocalStorage;

public enum LocalMessageKind
{
    Text,
    File
}

public sealed record LocalMessageRecord(
    Guid Id,
    Guid RoomId,
    Guid SenderId,
    bool IsOutgoing,
    LocalMessageKind Kind,
    string? Text,
    Guid? TransferId,
    string? FileName,
    string? ContentType,
    long? FileSize,
    string? LocalPath,
    DateTimeOffset CreatedAtUtc);

public enum IncomingChunkStatus
{
    Duplicate,
    Progress,
    Completed
}

public sealed record IncomingChunkResult(
    IncomingChunkStatus Status,
    int ReceivedChunks,
    int TotalChunks,
    LocalMessageRecord? Message);

public sealed class LocalHistoryStore : IAsyncDisposable
{
    private static readonly long IncompleteTransferRetentionMilliseconds =
        (long)TimeSpan.FromHours(24).TotalMilliseconds;

    private readonly string _databasePath;
    private readonly string _incomingDirectory;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _initialized;
    private bool _disposed;

    static LocalHistoryStore()
    {
        SQLitePCL.Batteries_V2.Init();
    }

    public LocalHistoryStore(string databasePath)
    {
        _databasePath = Path.GetFullPath(databasePath);
        string directory =
            Path.GetDirectoryName(_databasePath)
            ?? throw new ArgumentException(
                "Не удалось определить каталог локальной базы.",
                nameof(databasePath));
        _incomingDirectory = Path.Combine(directory, "incoming");
    }

    public static string GetDefaultDatabasePath(Guid userId)
    {
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Messenger",
            "users",
            userId.ToString("N"),
            "history.db");
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_initialized)
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_databasePath)!);
            Directory.CreateDirectory(_incomingDirectory);
            await using LocalHistoryDbContext database = CreateContext();
            await BaselineLegacyDatabaseAsync(database, cancellationToken)
                .ConfigureAwait(false);
            await database.Database
                .MigrateAsync(cancellationToken)
                .ConfigureAwait(false);
            await CleanupIncompleteTransfersAsync(database, cancellationToken)
                .ConfigureAwait(false);
            _initialized = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<LocalMessageRecord> StoreOutgoingTextAsync(
        Guid messageId,
        Guid roomId,
        Guid senderId,
        string text,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        await EnsureInitializedAsync(cancellationToken);
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var entity = new LocalMessageEntity
        {
            Id = messageId,
            RoomId = roomId,
            SenderId = senderId,
            IsOutgoing = true,
            Kind = nameof(LocalMessageKind.Text),
            Text = text,
            CreatedAtUnixMs = now
        };
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using LocalHistoryDbContext database = CreateContext();
            database.Messages.Add(entity);
            await database.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }

        return ToRecord(entity);
    }

    public async Task<LocalMessageRecord> StoreOutgoingFileAsync(
        Guid transferId,
        Guid roomId,
        Guid senderId,
        FileTransferResult transfer,
        string? localPath,
        CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var entity = new LocalMessageEntity
        {
            Id = transferId,
            RoomId = roomId,
            SenderId = senderId,
            IsOutgoing = true,
            Kind = nameof(LocalMessageKind.File),
            TransferId = transferId,
            FileName = transfer.FileName,
            ContentType = transfer.ContentType,
            FileSize = transfer.OriginalSize,
            LocalPath = localPath,
            CreatedAtUnixMs = now
        };
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using LocalHistoryDbContext database = CreateContext();
            database.Messages.Add(entity);
            await database.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }

        return ToRecord(entity);
    }

    public async Task<IReadOnlyList<LocalMessageRecord>> GetRoomMessagesAsync(
        Guid roomId,
        CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using LocalHistoryDbContext database = CreateContext();
            List<LocalMessageEntity> messages = await database.Messages
                .AsNoTracking()
                .Where(message => message.RoomId == roomId)
                .OrderBy(message => message.CreatedAtUnixMs)
                .ThenBy(message => message.Id)
                .ToListAsync(cancellationToken);
            return messages.Select(ToRecord).ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IncomingChunkResult> StoreIncomingTextAsync(
        EncryptedEnvelope envelope,
        string text,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentNullException.ThrowIfNull(text);
        await EnsureInitializedAsync(cancellationToken);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using LocalHistoryDbContext database = CreateContext();
            ProcessedMessageEntity? processed =
                await database.ProcessedMessages.FindAsync(
                    [envelope.MessageId],
                    cancellationToken);
            if (processed is not null)
            {
                return new IncomingChunkResult(
                    IncomingChunkStatus.Duplicate,
                    ReceivedChunks: 1,
                    TotalChunks: 1,
                    Message: null);
            }

            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var message = new LocalMessageEntity
            {
                Id = envelope.MessageId,
                RoomId = envelope.RoomId,
                SenderId = envelope.SenderId,
                IsOutgoing = false,
                Kind = nameof(LocalMessageKind.Text),
                Text = text,
                CreatedAtUnixMs = now
            };
            database.Messages.Add(message);
            database.ProcessedMessages.Add(new ProcessedMessageEntity
            {
                MessageId = envelope.MessageId,
                RoomId = envelope.RoomId,
                Kind = nameof(LocalMessageKind.Text),
                FragmentIndex = 0,
                ProcessedAtUnixMs = now
            });
            await database.SaveChangesAsync(cancellationToken);
            return new IncomingChunkResult(
                IncomingChunkStatus.Completed,
                ReceivedChunks: 1,
                TotalChunks: 1,
                ToRecord(message));
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IncomingChunkResult> StoreIncomingFileChunkAsync(
        EncryptedEnvelope envelope,
        FileChunkPayload payload,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentNullException.ThrowIfNull(payload);
        if (envelope.Kind != EncryptedPayloadKind.FileChunk
            || envelope.TransferId is not { } transferId
            || payload.TransferId != transferId
            || payload.FragmentIndex != envelope.FragmentIndex
            || payload.FragmentCount != envelope.FragmentCount
            || payload.OriginalSize > FileChunkFormat.MaximumOriginalSizeBytes)
        {
            throw new InvalidDataException(
                "Метаданные файлового фрагмента не совпадают с внешним конвертом.");
        }

        await EnsureInitializedAsync(cancellationToken);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using LocalHistoryDbContext database = CreateContext();
            ProcessedMessageEntity? processed =
                await database.ProcessedMessages.FindAsync(
                    [envelope.MessageId],
                    cancellationToken);
            if (processed is not null)
            {
                IncomingTransferEntity? existingTransfer =
                    await database.Transfers.FindAsync(
                        [transferId],
                        cancellationToken);
                return new IncomingChunkResult(
                    IncomingChunkStatus.Duplicate,
                    existingTransfer?.ReceivedCount ?? 0,
                    existingTransfer?.FragmentCount ?? payload.FragmentCount,
                    Message: null);
            }

            IncomingTransferEntity? transfer =
                await database.Transfers.FindAsync(
                    [transferId],
                    cancellationToken);
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (transfer is null)
            {
                transfer = new IncomingTransferEntity
                {
                    TransferId = transferId,
                    RoomId = envelope.RoomId,
                    SenderId = envelope.SenderId,
                    FileName = payload.FileName,
                    ContentType = payload.ContentType,
                    OriginalSize = payload.OriginalSize,
                    FragmentCount = payload.FragmentCount,
                    ReceivedCount = 0,
                    StagingPath = Path.Combine(
                        _incomingDirectory,
                        $"{transferId:N}.bin"),
                    CreatedAtUnixMs = now
                };
                database.Transfers.Add(transfer);
            }
            else if (transfer.RoomId != envelope.RoomId
                || transfer.SenderId != envelope.SenderId
                || transfer.FileName != payload.FileName
                || transfer.ContentType != payload.ContentType
                || transfer.OriginalSize != payload.OriginalSize
                || transfer.FragmentCount != payload.FragmentCount)
            {
                throw new InvalidDataException(
                    "Метаданные фрагментов одной передачи не совпадают.");
            }

            IncomingFragmentEntity? existingFragment =
                await database.Fragments.FindAsync(
                    [transferId, payload.FragmentIndex],
                    cancellationToken);
            if (existingFragment is null)
            {
                await WriteFileFragmentAsync(
                    transfer.StagingPath,
                    payload,
                    transfer.OriginalSize,
                    (long)payload.FragmentIndex
                        * FileChunkFormat.PlaintextChunkSizeBytes,
                    cancellationToken);
                database.Fragments.Add(new IncomingFragmentEntity
                {
                    TransferId = transferId,
                    FragmentIndex = payload.FragmentIndex,
                    MessageId = envelope.MessageId,
                    StoredAtUnixMs = now
                });
                transfer.ReceivedCount++;
            }

            database.ProcessedMessages.Add(new ProcessedMessageEntity
            {
                MessageId = envelope.MessageId,
                RoomId = envelope.RoomId,
                Kind = nameof(LocalMessageKind.File),
                FragmentIndex = payload.FragmentIndex,
                ProcessedAtUnixMs = now
            });

            if (existingFragment is not null
                && transfer.CompletedAtUnixMs is not null)
            {
                await database.SaveChangesAsync(cancellationToken);
                return new IncomingChunkResult(
                    IncomingChunkStatus.Duplicate,
                    transfer.ReceivedCount,
                    transfer.FragmentCount,
                    Message: null);
            }

            LocalMessageRecord? completed = null;
            IncomingChunkStatus status = IncomingChunkStatus.Progress;
            if (transfer.ReceivedCount == transfer.FragmentCount)
            {
                FileInfo file = new(transfer.StagingPath);
                if (!file.Exists || file.Length != transfer.OriginalSize)
                {
                    throw new InvalidDataException(
                        "Собранный файл не соответствует исходному размеру.");
                }

                transfer.CompletedAtUnixMs = now;
                var message = new LocalMessageEntity
                {
                    Id = transfer.TransferId,
                    RoomId = transfer.RoomId,
                    SenderId = transfer.SenderId,
                    IsOutgoing = false,
                    Kind = nameof(LocalMessageKind.File),
                    TransferId = transfer.TransferId,
                    FileName = transfer.FileName,
                    ContentType = transfer.ContentType,
                    FileSize = transfer.OriginalSize,
                    LocalPath = transfer.StagingPath,
                    CreatedAtUnixMs = now
                };
                database.Messages.Add(message);
                completed = ToRecord(message);
                status = IncomingChunkStatus.Completed;
            }

            await database.SaveChangesAsync(cancellationToken);
            return new IncomingChunkResult(
                status,
                transfer.ReceivedCount,
                transfer.FragmentCount,
                completed);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> DiscardIncompleteTransferAsync(
        Guid transferId,
        CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using LocalHistoryDbContext database = CreateContext();
            IncomingTransferEntity? transfer =
                await database.Transfers.FindAsync(
                    [transferId],
                    cancellationToken);
            if (transfer is null || transfer.CompletedAtUnixMs is not null)
            {
                return false;
            }

            try
            {
                File.Delete(transfer.StagingPath);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                throw new IOException(
                    "Не удалось удалить незавершённую передачу файла.",
                    exception);
            }

            List<IncomingFragmentEntity> fragments = await database.Fragments
                .Where(fragment => fragment.TransferId == transferId)
                .ToListAsync(cancellationToken);
            Guid[] messageIds = fragments
                .Select(fragment => fragment.MessageId)
                .ToArray();
            if (messageIds.Length > 0)
            {
                List<ProcessedMessageEntity> processed =
                    await database.ProcessedMessages
                        .Where(message => messageIds.Contains(message.MessageId))
                        .ToListAsync(cancellationToken);
                database.ProcessedMessages.RemoveRange(processed);
            }

            database.Fragments.RemoveRange(fragments);
            database.Transfers.Remove(transfer);
            await database.SaveChangesAsync(cancellationToken);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await _gate.WaitAsync().ConfigureAwait(false);
        _gate.Release();
        _gate.Dispose();
    }

    private async Task EnsureInitializedAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_initialized)
        {
            await InitializeAsync(cancellationToken);
        }
    }

    private LocalHistoryDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<LocalHistoryDbContext>()
            .UseSqlite(
                $"Data Source={_databasePath};Default Timeout=5;Pooling=False")
            .Options;
        return new LocalHistoryDbContext(options);
    }

    private static async Task BaselineLegacyDatabaseAsync(
        LocalHistoryDbContext database,
        CancellationToken cancellationToken)
    {
        await database.Database
            .OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        try
        {
            DbConnection connection =
                database.Database.GetDbConnection();
            if (await TableExistsAsync(
                    connection,
                    "__EFMigrationsHistory",
                    cancellationToken)
                || !await TableExistsAsync(
                    connection,
                    "messages",
                    cancellationToken))
            {
                return;
            }

            string? firstMigration =
                database.Database.GetMigrations().FirstOrDefault();
            if (firstMigration is null)
            {
                throw new InvalidOperationException(
                    "В проекте отсутствуют миграции локальной истории.");
            }

            await using DbCommand create = connection.CreateCommand();
            create.CommandText =
                """
                CREATE TABLE "__EFMigrationsHistory" (
                    "MigrationId" TEXT NOT NULL CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY,
                    "ProductVersion" TEXT NOT NULL
                );
                """;
            await create.ExecuteNonQueryAsync(cancellationToken);

            await using DbCommand insert = connection.CreateCommand();
            insert.CommandText =
                """
                INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
                VALUES ($migrationId, $productVersion);
                """;
            DbParameter migration = insert.CreateParameter();
            migration.ParameterName = "$migrationId";
            migration.Value = firstMigration;
            insert.Parameters.Add(migration);
            DbParameter version = insert.CreateParameter();
            version.ParameterName = "$productVersion";
            version.Value = "10.0.15";
            insert.Parameters.Add(version);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            await database.Database.CloseConnectionAsync();
        }
    }

    private static async Task<bool> TableExistsAsync(
        DbConnection connection,
        string tableName,
        CancellationToken cancellationToken)
    {
        await using DbCommand command = connection.CreateCommand();
        command.CommandText =
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $name;";
        DbParameter name = command.CreateParameter();
        name.ParameterName = "$name";
        name.Value = tableName;
        command.Parameters.Add(name);
        object? result = await command.ExecuteScalarAsync(cancellationToken);
        return Convert.ToInt64(result) > 0;
    }

    private async Task CleanupIncompleteTransfersAsync(
        LocalHistoryDbContext database,
        CancellationToken cancellationToken)
    {
        long cutoff = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            - IncompleteTransferRetentionMilliseconds;
        List<IncomingTransferEntity> stale = await database.Transfers
            .Where(transfer =>
                transfer.CompletedAtUnixMs == null
                && transfer.CreatedAtUnixMs < cutoff)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (IncomingTransferEntity transfer in stale)
        {
            string stagingPath = Path.Combine(
                _incomingDirectory,
                $"{transfer.TransferId:N}.bin");
            try
            {
                File.Delete(stagingPath);
                database.Transfers.Remove(transfer);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
            }
        }

        if (database.ChangeTracker.HasChanges())
        {
            await database.SaveChangesAsync(cancellationToken)
                .ConfigureAwait(false);
        }

        string[] transferPaths = await database.Transfers
            .AsNoTracking()
            .Select(transfer => transfer.StagingPath)
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);
        string[] messagePaths = await database.Messages
            .AsNoTracking()
            .Where(message => message.LocalPath != null)
            .Select(message => message.LocalPath!)
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);
        var tracked = transferPaths
            .Concat(messagePaths)
            .Select(Path.GetFullPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        DateTime cutoffUtc = DateTime.UtcNow.Subtract(
            TimeSpan.FromMilliseconds(
                IncompleteTransferRetentionMilliseconds));
        foreach (string path in Directory.EnumerateFiles(
            _incomingDirectory,
            "*.bin"))
        {
            try
            {
                if (!tracked.Contains(Path.GetFullPath(path))
                    && File.GetLastWriteTimeUtc(path) < cutoffUtc)
                {
                    File.Delete(path);
                }
            }
            catch (Exception exception) when (
                exception is IOException
                    or UnauthorizedAccessException)
            {
            }
        }
    }

    private static async Task WriteFileFragmentAsync(
        string path,
        FileChunkPayload payload,
        long originalSize,
        long offset,
        CancellationToken cancellationToken)
    {
        using Microsoft.Win32.SafeHandles.SafeFileHandle handle =
            File.OpenHandle(
                path,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.Read,
                FileOptions.Asynchronous);
        RandomAccess.SetLength(handle, originalSize);
        if (payload.Data.Length > 0)
        {
            await RandomAccess.WriteAsync(
                handle,
                payload.Data,
                offset,
                cancellationToken);
        }
    }

    private static LocalMessageRecord ToRecord(LocalMessageEntity entity)
    {
        return new LocalMessageRecord(
            entity.Id,
            entity.RoomId,
            entity.SenderId,
            entity.IsOutgoing,
            Enum.Parse<LocalMessageKind>(entity.Kind, ignoreCase: false),
            entity.Text,
            entity.TransferId,
            entity.FileName,
            entity.ContentType,
            entity.FileSize,
            entity.LocalPath,
            DateTimeOffset.FromUnixTimeMilliseconds(entity.CreatedAtUnixMs));
    }
}
