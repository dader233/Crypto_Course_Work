using Messenger.Server.Auth;
using Microsoft.EntityFrameworkCore;

namespace Messenger.Server.Persistence;

public sealed class MessengerDbContext(DbContextOptions<MessengerDbContext> options)
    : DbContext(options)
{
    public DbSet<UserAccount> Users => Set<UserAccount>();

    public DbSet<UserSession> Sessions => Set<UserSession>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ConfigureUsers(modelBuilder);
        ConfigureSessions(modelBuilder);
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
}
