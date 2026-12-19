using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Mizan.Core.Entities;

namespace Mizan.Infrastructure.Persistence.Configurations;

public class CollectionPromiseConfiguration : IEntityTypeConfiguration<CollectionPromise>
{
    public void Configure(EntityTypeBuilder<CollectionPromise> builder)
    {
        builder.ToTable("collection_promises");

        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(p => p.OwnerUserId).HasColumnName("owner_user_id").IsRequired();
        builder.Property(p => p.ContactId).HasColumnName("contact_id");
        builder.Property(p => p.ContactName).HasColumnName("contact_name").HasMaxLength(100).IsRequired();
        builder.Property(p => p.PhoneNumber).HasColumnName("phone_number").HasMaxLength(20);
        builder.Property(p => p.InstallmentId).HasColumnName("installment_id");
        builder.Property(p => p.Amount).HasColumnName("amount").HasPrecision(18, 2).IsRequired();
        // تاريخ عمل (يوم) مش لحظة UTC — نفس أسلوب تواريخ الأقساط
        builder.Property(p => p.PromisedDate).HasColumnName("promised_date")
            .HasConversion(v => v, v => v).IsRequired();
        builder.Property(p => p.Status).HasColumnName("status").IsRequired();
        builder.Property(p => p.Note).HasColumnName("note").HasMaxLength(500);
        builder.Property(p => p.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(p => p.UpdatedAt).HasColumnName("updated_at").IsRequired();

        builder.HasIndex(p => new { p.OwnerUserId, p.CreatedAt })
            .HasDatabaseName("ix_collection_promises_owner_created");

        builder.HasOne(p => p.Owner)
            .WithMany()
            .HasForeignKey(p => p.OwnerUserId)
            .OnDelete(DeleteBehavior.Cascade);

        // NoAction في قاعدة البيانات: SetNull هنا مع Cascade صاحب المحل
        // بيعمل multiple cascade paths في SQL Server (خطأ 1785) لأن حذف
        // صاحب المحل بيكاسكيد لعملائه. ClientSetNull بيصفّر الرابط من التطبيق.
        builder.HasOne(p => p.Contact)
            .WithMany()
            .HasForeignKey(p => p.ContactId)
            .OnDelete(DeleteBehavior.ClientSetNull);

        builder.HasOne(p => p.Installment)
            .WithMany()
            .HasForeignKey(p => p.InstallmentId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
