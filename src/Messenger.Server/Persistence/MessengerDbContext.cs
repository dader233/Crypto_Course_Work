using Messenger.Server.Auth;
using Messenger.Server.Contacts;
using Microsoft.EntityFrameworkCore;

namespace Messenger.Server.Persistence;

public sealed class MessengerDbContext(DbContextOptions<MessengerDbContext> options)
    : DbContext(options)
{
    public DbSet<UserAccount> Users => Set<UserAccount>();

    public DbSet<UserSession> Sessions => Set<UserSession>();

    public DbSet<ContactRelationship> Contacts => Set<ContactRelationship>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ConfigureUsers(modelBuilder);
        ConfigureSessions(modelBuilder);
        ConfigureContacts(modelBuilder);
    }

    private static void ConfigureUsers(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<UserAccount>(entity =>
        {
            entity.ToTable("users");
            entity.HasKey(user => user.Id).HasName("pk_users");

            entity.Property(user => user.Id).HasColumnName("user_id");
            entity.Property(user => user.Login)
                .HasColumnName("login")
                .HasMaxLength(LoginRules.MaximumLength)
                .IsRequired();
            entity.Property(user => user.PasswordHash)
                .HasColumnName("password_hash")
                .IsRequired();
            entity.Property(user => user.PasswordSalt)
                .HasColumnName("password_salt")
                .IsRequired();
            entity.Property(user => user.PasswordIterations)
                .HasColumnName("password_iterations")
                .IsRequired();
            entity.Property(user => user.CreatedAtUtc)
                .HasColumnName("created_at_utc")
                .IsRequired();

            entity.HasIndex(user => user.Login)
                .IsUnique()
                .HasDatabaseName("ux_users_login");
        });
    }

    private static void ConfigureSessions(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<UserSession>(entity =>
        {
            entity.ToTable("sessions");
            entity.HasKey(session => session.Id).HasName("pk_sessions");

            entity.Property(session => session.Id).HasColumnName("session_id");
            entity.Property(session => session.UserId).HasColumnName("user_id");
            entity.Property(session => session.TokenHash)
                .HasColumnName("token_hash")
                .HasMaxLength(SessionTokens.HashLength)
                .IsRequired();
            entity.Property(session => session.CreatedAtUtc)
                .HasColumnName("created_at_utc")
                .IsRequired();
            entity.Property(session => session.ExpiresAtUtc)
                .HasColumnName("expires_at_utc")
                .IsRequired();
            entity.Property(session => session.RevokedAtUtc)
                .HasColumnName("revoked_at_utc");

            entity.HasIndex(session => session.TokenHash)
                .IsUnique()
                .HasDatabaseName("ux_sessions_token_hash");
            entity.HasIndex(session => session.UserId)
                .HasDatabaseName("ix_sessions_user_id");
            entity.HasIndex(session => session.ExpiresAtUtc)
                .HasDatabaseName("ix_sessions_expires_at_utc");

            entity.HasOne(session => session.User)
                .WithMany(user => user.Sessions)
                .HasForeignKey(session => session.UserId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("fk_sessions_users");
        });
    }

    private static void ConfigureContacts(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ContactRelationship>(entity =>
        {
            entity.ToTable("contacts");
            entity.HasKey(contact => new { contact.UserLowId, contact.UserHighId })
                .HasName("pk_contacts");

            entity.Property(contact => contact.UserLowId).HasColumnName("user_low_id");
            entity.Property(contact => contact.UserHighId).HasColumnName("user_high_id");
            entity.Property(contact => contact.RequesterId).HasColumnName("requester_id");
            entity.Property(contact => contact.AddresseeId).HasColumnName("addressee_id");
            entity.Property(contact => contact.Status)
                .HasColumnName("status")
                .HasConversion<string>()
                .HasMaxLength(16)
                .IsRequired();
            entity.Property(contact => contact.CreatedAtUtc)
                .HasColumnName("created_at_utc")
                .IsRequired();
            entity.Property(contact => contact.AcceptedAtUtc)
                .HasColumnName("accepted_at_utc");

            entity.HasIndex(contact => new { contact.RequesterId, contact.Status })
                .HasDatabaseName("ix_contacts_requester_status");
            entity.HasIndex(contact => new { contact.AddresseeId, contact.Status })
                .HasDatabaseName("ix_contacts_addressee_status");

            entity.HasOne<UserAccount>()
                .WithMany()
                .HasForeignKey(contact => contact.RequesterId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("fk_contacts_requester");
            entity.HasOne<UserAccount>()
                .WithMany()
                .HasForeignKey(contact => contact.AddresseeId)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("fk_contacts_addressee");
        });
    }
}
