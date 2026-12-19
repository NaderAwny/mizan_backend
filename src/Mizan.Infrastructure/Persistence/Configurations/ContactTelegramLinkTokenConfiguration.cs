using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Mizan.Core.Entities;

namespace Mizan.Infrastructure.Persistence.Configurations;

public class ContactTelegramLinkTokenConfiguration : IEntityTypeConfiguration<ContactTelegramLinkToken>
{
    public void Configure(EntityTypeBuilder<ContactTelegramLinkToken> builder)
    {
        builder.ToTable("contact_telegram_link_tokens");

        builder.HasKey(t => t.Id);
        builder.Property(t => t.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(t => t.OwnerUserId).HasColumnName("owner_user_id").IsRequired();
        builder.Property(t => t.ContactId).HasColumnName("contact_id").IsRequired();
        builder.Property(t => t.TokenHash).HasColumnName("token_hash").HasMaxLength(64).IsRequired();
        builder.Property(t => t.ExpiresAt).HasColumnName("expires_at").IsRequired();
        builder.Property(t => t.UsedAt).HasColumnName("used_at");
        builder.Property(t => t.RevokedAt).HasColumnName("revoked_at");
        builder.Property(t => t.CreatedAt).HasColumnName("created_at").IsRequired();

        builder.HasIndex(t => t.TokenHash)
            .HasDatabaseName("ix_contact_telegram_link_tokens_token_hash");
        builder.HasIndex(t => new { t.OwnerUserId, t.ContactId })
            .HasDatabaseName("ix_contact_telegram_link_tokens_owner_contact");

        builder.HasOne(t => t.Owner)
            .WithMany()
            .HasForeignKey(t => t.OwnerUserId)
            .OnDelete(DeleteBehavior.Cascade);

        // NoAction: Cascade هنا مع Cascade صاحب المحل بيعمل multiple
        // cascade paths في SQL Server (خطأ 1785) لأن حذف صاحب المحل
        // بيكاسكيد لعملائه أصلاً.
        builder.HasOne(t => t.Contact)
            .WithMany()
            .HasForeignKey(t => t.ContactId)
            .OnDelete(DeleteBehavior.NoAction);
    }
}
