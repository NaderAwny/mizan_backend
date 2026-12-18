using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Mizan.Core.Entities;

namespace Mizan.Infrastructure.Persistence.Configurations;

public class ImportedPaymentEventConfiguration : IEntityTypeConfiguration<ImportedPaymentEvent>
{
    public void Configure(EntityTypeBuilder<ImportedPaymentEvent> builder)
    {
        builder.ToTable("imported_payment_events");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id)
            .HasColumnName("id")
            .ValueGeneratedNever();

        builder.Property(e => e.OwnerUserId)
            .HasColumnName("owner_user_id")
            .IsRequired();

        builder.Property(e => e.Provider)
            .HasColumnName("provider")
            .IsRequired();

        builder.Property(e => e.Amount)
            .HasColumnName("amount")
            .HasPrecision(18, 2)
            .IsRequired();

        builder.Property(e => e.Direction)
            .HasColumnName("direction")
            .IsRequired();

        builder.Property(e => e.SenderName)
            .HasColumnName("sender_name")
            .HasMaxLength(200)
            .IsRequired(false);

        builder.Property(e => e.SenderPhone)
            .HasColumnName("sender_phone")
            .HasMaxLength(30)
            .IsRequired(false);

        builder.Property(e => e.ExternalReference)
            .HasColumnName("external_reference")
            .HasMaxLength(100)
            .IsRequired(false);

        builder.Property(e => e.OccurredAt)
            .HasColumnName("occurred_at")
            .IsRequired();

        builder.Property(e => e.Confidence)
            .HasColumnName("confidence")
            .HasPrecision(5, 4)
            .IsRequired(false);

        builder.Property(e => e.Status)
            .HasColumnName("status")
            .HasDefaultValue(Core.Enums.ImportedPaymentStatus.Pending)
            .IsRequired();

        builder.Property(e => e.TransactionId)
            .HasColumnName("transaction_id")
            .IsRequired(false);

        builder.Property(e => e.ContactId)
            .HasColumnName("contact_id")
            .IsRequired(false);

        builder.Property(e => e.InstallmentId)
            .HasColumnName("installment_id")
            .IsRequired(false);

        builder.Property(e => e.ConfirmedAt)
            .HasColumnName("confirmed_at")
            .IsRequired(false);

        builder.Property(e => e.CreatedAt)
            .HasColumnName("created_at")
            .IsRequired();

        builder.Property(e => e.UpdatedAt)
            .HasColumnName("updated_at")
            .IsRequired();

        // Restrict everywhere to avoid multiple cascade paths in SQL Server;
        // the event is an audit record and must survive contact/installment cleanup attempts.
        builder.HasOne(e => e.Owner)
            .WithMany()
            .HasForeignKey(e => e.OwnerUserId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(e => e.Transaction)
            .WithMany()
            .HasForeignKey(e => e.TransactionId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(e => e.Contact)
            .WithMany()
            .HasForeignKey(e => e.ContactId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(e => e.Installment)
            .WithMany()
            .HasForeignKey(e => e.InstallmentId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(e => new { e.OwnerUserId, e.Status, e.OccurredAt })
            .HasDatabaseName("IX_imported_payment_events_owner_user_id_status_occurred_at");

        // نفس التحويل ما يتسجلش مرتين لنفس المالك. الفلتر بيستثني المرجع الفارغ
        // عشان الأحداث من غير رقم مرجعي ما تصطدمش ببعضها.
        builder.HasIndex(e => new { e.OwnerUserId, e.ExternalReference })
            .IsUnique()
            .HasFilter("[external_reference] IS NOT NULL")
            .HasDatabaseName("IX_imported_payment_events_owner_user_id_external_reference");
    }
}
