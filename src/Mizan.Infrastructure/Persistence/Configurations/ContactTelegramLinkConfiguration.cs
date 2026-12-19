using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Mizan.Core.Entities;

namespace Mizan.Infrastructure.Persistence.Configurations;

public class ContactTelegramLinkConfiguration : IEntityTypeConfiguration<ContactTelegramLink>
{
    public void Configure(EntityTypeBuilder<ContactTelegramLink> builder)
    {
        builder.ToTable("contact_telegram_links");

        builder.HasKey(l => l.Id);
        builder.Property(l => l.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(l => l.OwnerUserId).HasColumnName("owner_user_id").IsRequired();
        builder.Property(l => l.ContactId).HasColumnName("contact_id").IsRequired();
        builder.Property(l => l.ChatId).HasColumnName("chat_id").IsRequired();
        builder.Property(l => l.Username).HasColumnName("username").HasMaxLength(100);
        builder.Property(l => l.ConsentGrantedAt).HasColumnName("consent_granted_at");
        builder.Property(l => l.ConsentRevokedAt).HasColumnName("consent_revoked_at");
        builder.Property(l => l.ConsentRevokedReason).HasColumnName("consent_revoked_reason").HasMaxLength(50);
        builder.Property(l => l.LinkedAt).HasColumnName("linked_at").IsRequired();
        builder.Property(l => l.UpdatedAt).HasColumnName("updated_at").IsRequired();

        // ربط واحد لكل عميل عند صاحب المحل؛ نفس المحادثة ممكن تكون عميل عند أكتر من محل
        builder.HasIndex(l => new { l.OwnerUserId, l.ContactId })
            .IsUnique()
            .HasDatabaseName("ix_contact_telegram_links_owner_contact");
        builder.HasIndex(l => l.ChatId)
            .HasDatabaseName("ix_contact_telegram_links_chat_id");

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
    }
}
