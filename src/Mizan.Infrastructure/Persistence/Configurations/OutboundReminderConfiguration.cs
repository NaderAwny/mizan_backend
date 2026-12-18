using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Mizan.Core.Entities;

namespace Mizan.Infrastructure.Persistence.Configurations;

public class OutboundReminderConfiguration : IEntityTypeConfiguration<OutboundReminder>
{
    public void Configure(EntityTypeBuilder<OutboundReminder> builder)
    {
        builder.ToTable("outbound_reminders");

        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id)
            .HasColumnName("id")
            .ValueGeneratedNever();

        builder.Property(r => r.OwnerUserId)
            .HasColumnName("owner_user_id")
            .IsRequired();

        builder.Property(r => r.ShopId)
            .HasColumnName("shop_id")
            .IsRequired();

        builder.Property(r => r.ContactId)
            .HasColumnName("contact_id")
            .IsRequired();

        builder.Property(r => r.InstallmentId)
            .HasColumnName("installment_id")
            .IsRequired();

        builder.Property(r => r.Channel)
            .HasColumnName("channel")
            .IsRequired();

        builder.Property(r => r.Stage)
            .HasColumnName("stage")
            .HasMaxLength(50)
            .IsRequired();

        builder.Property(r => r.MessageText)
            .HasColumnName("message_text")
            .HasMaxLength(1000)
            .IsRequired();

        builder.Property(r => r.Status)
            .HasColumnName("status")
            .HasDefaultValue(Core.Enums.OutboundReminderStatus.Queued)
            .IsRequired();

        builder.Property(r => r.QueuedAt)
            .HasColumnName("queued_at")
            .IsRequired();

        builder.Property(r => r.SentAt)
            .HasColumnName("sent_at")
            .IsRequired(false);

        builder.Property(r => r.SkipReason)
            .HasColumnName("skip_reason")
            .HasMaxLength(500)
            .IsRequired(false);

        builder.Property(r => r.ProviderMessageId)
            .HasColumnName("provider_message_id")
            .HasMaxLength(200)
            .IsRequired(false);

        builder.Property(r => r.DeliveredAt)
            .HasColumnName("delivered_at")
            .IsRequired(false);

        builder.Property(r => r.RepliedAt)
            .HasColumnName("replied_at")
            .IsRequired(false);

        builder.Property(r => r.FailureReason)
            .HasColumnName("failure_reason")
            .HasMaxLength(500)
            .IsRequired(false);

        builder.Property(r => r.CreatedAt)
            .HasColumnName("created_at")
            .IsRequired();

        builder.Property(r => r.UpdatedAt)
            .HasColumnName("updated_at")
            .IsRequired();

        // Restrict (not Cascade) for owner/shop/contact to avoid multiple cascade paths in SQL Server;
        // deleting an installment removes its reminders.
        builder.HasOne(r => r.Owner)
            .WithMany()
            .HasForeignKey(r => r.OwnerUserId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(r => r.Shop)
            .WithMany()
            .HasForeignKey(r => r.ShopId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(r => r.Contact)
            .WithMany()
            .HasForeignKey(r => r.ContactId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(r => r.Installment)
            .WithMany()
            .HasForeignKey(r => r.InstallmentId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(r => new { r.OwnerUserId, r.Status })
            .HasDatabaseName("IX_outbound_reminders_owner_user_id_status");

        builder.HasIndex(r => new { r.InstallmentId, r.Stage, r.Channel })
            .IsUnique()
            .HasDatabaseName("IX_outbound_reminders_installment_id_stage_channel");

        builder.HasIndex(r => r.ProviderMessageId)
            .HasDatabaseName("IX_outbound_reminders_provider_message_id");
    }
}
