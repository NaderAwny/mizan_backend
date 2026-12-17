using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Mizan.Core.Entities;

namespace Mizan.Infrastructure.Persistence.Configurations;

public class AssistantSessionConfiguration : IEntityTypeConfiguration<AssistantSession>
{
    public void Configure(EntityTypeBuilder<AssistantSession> builder)
    {
        builder.ToTable("assistant_sessions");

        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id)
            .HasColumnName("id")
            .ValueGeneratedNever();

        builder.Property(s => s.UserId)
            .HasColumnName("user_id")
            .IsRequired();

        builder.Property(s => s.MessagesJson)
            .HasColumnName("messages_json")
            .IsRequired();

        builder.Property(s => s.StateJson)
            .HasColumnName("state_json")
            .IsRequired();

        builder.Property(s => s.CreatedAt)
            .HasColumnName("created_at")
            .IsRequired();

        builder.Property(s => s.LastActivityAt)
            .HasColumnName("last_activity_at")
            .IsRequired();

        builder.Property(s => s.ExpiresAt)
            .HasColumnName("expires_at")
            .IsRequired();

        // Concurrency token to prevent concurrent duplicate confirmations
        builder.Property(s => s.RowVersion)
            .HasColumnName("row_version")
            .IsRowVersion();

        builder.HasIndex(s => s.UserId)
            .HasDatabaseName("ix_assistant_sessions_user_id");

        builder.HasIndex(s => s.ExpiresAt)
            .HasDatabaseName("ix_assistant_sessions_expires_at");

        builder.HasOne(s => s.User)
            .WithMany(u => u.AssistantSessions)
            .HasForeignKey(s => s.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
