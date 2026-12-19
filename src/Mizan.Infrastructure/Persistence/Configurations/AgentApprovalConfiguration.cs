using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Mizan.Core.Entities;

namespace Mizan.Infrastructure.Persistence.Configurations;

public class AgentApprovalConfiguration : IEntityTypeConfiguration<AgentApproval>
{
    public void Configure(EntityTypeBuilder<AgentApproval> builder)
    {
        builder.ToTable("agent_approvals");

        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(a => a.OwnerUserId).HasColumnName("owner_user_id").IsRequired();
        builder.Property(a => a.Source).HasColumnName("source").HasMaxLength(50).IsRequired();
        builder.Property(a => a.Summary).HasColumnName("summary").HasMaxLength(1000).IsRequired();
        builder.Property(a => a.PayloadJson).HasColumnName("payload_json");
        builder.Property(a => a.Status).HasColumnName("status").IsRequired();
        builder.Property(a => a.DecidedByChatId).HasColumnName("decided_by_chat_id");
        builder.Property(a => a.DecidedAt).HasColumnName("decided_at");
        builder.Property(a => a.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(a => a.UpdatedAt).HasColumnName("updated_at").IsRequired();

        builder.HasIndex(a => new { a.OwnerUserId, a.Status })
            .HasDatabaseName("ix_agent_approvals_owner_status");

        builder.HasOne(a => a.Owner)
            .WithMany()
            .HasForeignKey(a => a.OwnerUserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
