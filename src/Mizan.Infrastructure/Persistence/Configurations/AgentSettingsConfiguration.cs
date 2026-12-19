using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Mizan.Core.Entities;

namespace Mizan.Infrastructure.Persistence.Configurations;

public class AgentSettingsConfiguration : IEntityTypeConfiguration<AgentSettings>
{
    public void Configure(EntityTypeBuilder<AgentSettings> builder)
    {
        builder.ToTable("agent_settings");

        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(s => s.OwnerUserId).HasColumnName("owner_user_id").IsRequired();
        builder.Property(s => s.Mode).HasColumnName("mode").IsRequired();
        builder.Property(s => s.MaxPostponeDays).HasColumnName("max_postpone_days").IsRequired();
        builder.Property(s => s.MaxDiscountPercent).HasColumnName("max_discount_percent").HasPrecision(5, 2).IsRequired();
        builder.Property(s => s.DoNotContactJson).HasColumnName("do_not_contact_json").IsRequired();
        builder.Property(s => s.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(s => s.UpdatedAt).HasColumnName("updated_at").IsRequired();

        builder.HasIndex(s => s.OwnerUserId)
            .IsUnique()
            .HasDatabaseName("ix_agent_settings_owner_user_id");

        builder.HasOne(s => s.Owner)
            .WithMany()
            .HasForeignKey(s => s.OwnerUserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
