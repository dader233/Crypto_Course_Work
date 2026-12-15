using Microsoft.EntityFrameworkCore;

namespace Messenger.Client.LocalStorage;

internal sealed class LocalHistoryDbContext(
    DbContextOptions<LocalHistoryDbContext> options)
    : DbContext(options)
{
    public DbSet<LocalMessageEntity> Messages => Set<LocalMessageEntity>();

    public DbSet<ProcessedMessageEntity> ProcessedMessages =>
        Set<ProcessedMessageEntity>();

    public DbSet<IncomingTransferEntity> Transfers =>
        Set<IncomingTransferEntity>();

    public DbSet<IncomingFragmentEntity> Fragments =>
        Set<IncomingFragmentEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<LocalMessageEntity>(entity =>
        {
            entity.ToTable("messages");
            entity.HasKey(message => message.Id).HasName("pk_messages");
            entity.Property(message => message.Id).HasColumnName("message_id");
            entity.Property(message => message.RoomId).HasColumnName("room_id");
            entity.Property(message => message.SenderId).HasColumnName("sender_id");
            entity.Property(message => message.IsOutgoing)
                .HasColumnName("is_outgoing");
            entity.Property(message => message.Kind)
                .HasColumnName("kind")
                .HasMaxLength(16);
            entity.Property(message => message.Text).HasColumnName("text");
            entity.Property(message => message.TransferId)
                .HasColumnName("transfer_id");
            entity.Property(message => message.FileName)
                .HasColumnName("file_name")
                .HasMaxLength(260);
            entity.Property(message => message.ContentType)
                .HasColumnName("content_type")
                .HasMaxLength(128);
            entity.Property(message => message.FileSize)
                .HasColumnName("file_size");
            entity.Property(message => message.LocalPath)
                .HasColumnName("local_path");
            entity.Property(message => message.CreatedAtUnixMs)
                .HasColumnName("created_at_unix_ms");
            entity.HasIndex(message => new
            {
                message.RoomId,
                message.CreatedAtUnixMs
            })
                .HasDatabaseName("ix_messages_room_created");
        });

        modelBuilder.Entity<ProcessedMessageEntity>(entity =>
        {
            entity.ToTable("processed_messages");
            entity.HasKey(message => message.MessageId)
                .HasName("pk_processed_messages");
            entity.Property(message => message.MessageId)
                .HasColumnName("message_id");
            entity.Property(message => message.RoomId).HasColumnName("room_id");
            entity.Property(message => message.Kind)
                .HasColumnName("kind")
                .HasMaxLength(16);
            entity.Property(message => message.FragmentIndex)
                .HasColumnName("fragment_index");
            entity.Property(message => message.ProcessedAtUnixMs)
                .HasColumnName("processed_at_unix_ms");
        });

        modelBuilder.Entity<IncomingTransferEntity>(entity =>
        {
            entity.ToTable("transfers");
            entity.HasKey(transfer => transfer.TransferId)
                .HasName("pk_transfers");
            entity.Property(transfer => transfer.TransferId)
                .HasColumnName("transfer_id");
            entity.Property(transfer => transfer.RoomId).HasColumnName("room_id");
            entity.Property(transfer => transfer.SenderId)
                .HasColumnName("sender_id");
            entity.Property(transfer => transfer.FileName)
                .HasColumnName("file_name")
                .HasMaxLength(260);
            entity.Property(transfer => transfer.ContentType)
                .HasColumnName("content_type")
                .HasMaxLength(128);
            entity.Property(transfer => transfer.OriginalSize)
                .HasColumnName("original_size");
            entity.Property(transfer => transfer.FragmentCount)
                .HasColumnName("fragment_count");
            entity.Property(transfer => transfer.ReceivedCount)
                .HasColumnName("received_count");
            entity.Property(transfer => transfer.StagingPath)
                .HasColumnName("staging_path");
            entity.Property(transfer => transfer.CreatedAtUnixMs)
                .HasColumnName("created_at_unix_ms");
            entity.Property(transfer => transfer.CompletedAtUnixMs)
                .HasColumnName("completed_at_unix_ms");
        });

        modelBuilder.Entity<IncomingFragmentEntity>(entity =>
        {
            entity.ToTable("transfer_fragments");
            entity.HasKey(fragment => new
            {
                fragment.TransferId,
                fragment.FragmentIndex
            })
                .HasName("pk_transfer_fragments");
            entity.Property(fragment => fragment.TransferId)
                .HasColumnName("transfer_id");
            entity.Property(fragment => fragment.FragmentIndex)
                .HasColumnName("fragment_index");
            entity.Property(fragment => fragment.MessageId)
                .HasColumnName("message_id");
            entity.Property(fragment => fragment.StoredAtUnixMs)
                .HasColumnName("stored_at_unix_ms");
            entity.HasOne<IncomingTransferEntity>()
                .WithMany()
                .HasForeignKey(fragment => fragment.TransferId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("fk_fragments_transfer");
        });
    }
}

internal sealed class LocalMessageEntity
{
    public Guid Id { get; set; }

    public Guid RoomId { get; set; }

    public Guid SenderId { get; set; }

    public bool IsOutgoing { get; set; }

    public string Kind { get; set; } = "Text";

    public string? Text { get; set; }

    public Guid? TransferId { get; set; }

    public string? FileName { get; set; }

    public string? ContentType { get; set; }

    public long? FileSize { get; set; }

    public string? LocalPath { get; set; }

    public long CreatedAtUnixMs { get; set; }
}

internal sealed class ProcessedMessageEntity
{
    public Guid MessageId { get; set; }

    public Guid RoomId { get; set; }

    public string Kind { get; set; } = string.Empty;

    public int FragmentIndex { get; set; }

    public long ProcessedAtUnixMs { get; set; }
}

internal sealed class IncomingTransferEntity
{
    public Guid TransferId { get; set; }

    public Guid RoomId { get; set; }

    public Guid SenderId { get; set; }

    public string FileName { get; set; } = string.Empty;

    public string ContentType { get; set; } = string.Empty;

    public long OriginalSize { get; set; }

    public int FragmentCount { get; set; }

    public int ReceivedCount { get; set; }

    public string StagingPath { get; set; } = string.Empty;

    public long CreatedAtUnixMs { get; set; }

    public long? CompletedAtUnixMs { get; set; }
}

internal sealed class IncomingFragmentEntity
{
    public Guid TransferId { get; set; }

    public int FragmentIndex { get; set; }

    public Guid MessageId { get; set; }

    public long StoredAtUnixMs { get; set; }
}
