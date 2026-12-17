using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Mizan.Core.Entities;

namespace Mizan.Infrastructure.Persistence.Configurations;

public class AssistantActionLogConfiguration : IEntityTypeConfiguration<AssistantActionLog>
{
    public void Configure(EntityTypeBuilder<AssistantActionLog> builder)
    {
        builder.ToTable("assistant_action_logs");

        builder.HasKey(l => l.Id);
        builder.Property(l => l.Id)
            .HasColumnName("id")
            .ValueGeneratedNever();

        builder.Property(l => l.OwnerUserId)
            .HasColumnName("owner_user_id")
            .IsRequired();

        // SessionId/ActionId مراجع منطقية فقط (من غير FK) عشان السجل يعيش بعد حذف الجلسة.
        builder.Property(l => l.SessionId)
            .HasColumnName("session_id")
            .IsRequired(false);

        builder.Property(l => l.ActionId)
            .HasColumnName("action_id")
            .IsRequired(false);

        builder.Property(l => l.EventType)
            .HasColumnName("event_type")
            .IsRequired();

        builder.Property(l => l.Intent)
            .HasColumnName("intent")
            .HasMaxLength(100)
            .IsRequired(false);

        builder.Property(l => l.Summary)
            .HasColumnName("summary")
            .HasMaxLength(500)
            .IsRequired(false);

        builder.Property(l => l.ConfirmationMethod)
            .HasColumnName("confirmation_method")
            .HasMaxLength(50)
            .IsRequired(false);

        builder.Property(l => l.Result)
            .HasColumnName("result")
            .IsRequired();

        builder.Property(l => l.CreatedAt)
            .HasColumnName("created_at")
            .IsRequired();

        builder.HasOne(l => l.Owner)
            .WithMany()
            .HasForeignKey(l => l.OwnerUserId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(l => new { l.OwnerUserId, l.EventType, l.CreatedAt })
            .HasDatabaseName("IX_assistant_action_logs_owner_user_id_event_type_created_at");

        builder.HasIndex(l => new { l.OwnerUserId, l.CreatedAt })
            .HasDatabaseName("IX_assistant_action_logs_owner_user_id_created_at");
    }
}
