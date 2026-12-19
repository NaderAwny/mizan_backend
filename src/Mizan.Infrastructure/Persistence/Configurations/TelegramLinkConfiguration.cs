using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Mizan.Core.Entities;

namespace Mizan.Infrastructure.Persistence.Configurations;

public class TelegramLinkConfiguration : IEntityTypeConfiguration<TelegramLink>
{
    public void Configure(EntityTypeBuilder<TelegramLink> builder)
    {
        builder.ToTable("telegram_links");

        builder.HasKey(l => l.Id);
        builder.Property(l => l.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(l => l.OwnerUserId).HasColumnName("owner_user_id").IsRequired();
        builder.Property(l => l.ChatId).HasColumnName("chat_id").IsRequired();
        builder.Property(l => l.Username).HasColumnName("username").HasMaxLength(100);
        builder.Property(l => l.LinkedAt).HasColumnName("linked_at").IsRequired();
        builder.Property(l => l.UpdatedAt).HasColumnName("updated_at").IsRequired();

        builder.HasIndex(l => l.OwnerUserId)
            .IsUnique()
            .HasDatabaseName("ix_telegram_links_owner_user_id");
        builder.HasIndex(l => l.ChatId)
            .IsUnique()
            .HasDatabaseName("ix_telegram_links_chat_id");

        builder.HasOne(l => l.Owner)
            .WithMany()
            .HasForeignKey(l => l.OwnerUserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
