using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Mizan.Core.Entities;

namespace Mizan.Infrastructure.Persistence.Configurations;

public class CollectionReminderLogConfiguration : IEntityTypeConfiguration<CollectionReminderLog>
{
    public void Configure(EntityTypeBuilder<CollectionReminderLog> builder)
    {
        builder.ToTable("collection_reminder_logs");

        builder.HasKey(l => l.Id);
        builder.Property(l => l.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(l => l.OwnerUserId).HasColumnName("owner_user_id").IsRequired();
        builder.Property(l => l.ContactId).HasColumnName("contact_id").IsRequired();
        builder.Property(l => l.InstallmentId).HasColumnName("installment_id");
        builder.Property(l => l.Channel).HasColumnName("channel").IsRequired();
        builder.Property(l => l.Status).HasColumnName("status").IsRequired();
        builder.Property(l => l.BlockReason).HasColumnName("block_reason").HasMaxLength(50);
        builder.Property(l => l.MessageText).HasColumnName("message_text").HasMaxLength(1000);
        builder.Property(l => l.Amount).HasColumnName("amount").HasPrecision(18, 2);
        // تاريخ عمل (يوم استحقاق) مش لحظة UTC — نفس أسلوب تواريخ الأقساط
        builder.Property(l => l.DueDate).HasColumnName("due_date")
            .HasConversion(v => v, v => v);
        builder.Property(l => l.Mode).HasColumnName("mode").HasMaxLength(20).IsRequired();
        builder.Property(l => l.ConfirmedByOwner).HasColumnName("confirmed_by_owner").IsRequired();
        builder.Property(l => l.CreatedAt).HasColumnName("created_at").IsRequired();

        builder.HasIndex(l => new { l.OwnerUserId, l.ContactId, l.CreatedAt })
            .HasDatabaseName("ix_collection_reminder_logs_owner_contact_created");

        builder.HasOne(l => l.Owner)
            .WithMany()
            .HasForeignKey(l => l.OwnerUserId)
            .OnDelete(DeleteBehavior.Cascade);

        // NoAction: Cascade هنا مع Cascade صاحب المحل بيعمل multiple
        // cascade paths في SQL Server (خطأ 1785) لأن حذف صاحب المحل
        // بيكاسكيد لعملائه أصلاً.
        builder.HasOne(l => l.Contact)
            .WithMany()
            .HasForeignKey(l => l.ContactId)
            .OnDelete(DeleteBehavior.NoAction);

        builder.HasOne(l => l.Installment)
            .WithMany()
            .HasForeignKey(l => l.InstallmentId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
