using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Mizan.Core.Entities;

namespace Mizan.Infrastructure.Persistence.Configurations;

public class CompanyFlowConfiguration : IEntityTypeConfiguration<CompanyFlow>
{
    public void Configure(EntityTypeBuilder<CompanyFlow> builder)
    {
        builder.ToTable("company_flows");

        builder.HasKey(f => f.Id);
        builder.Property(f => f.Id)
            .HasColumnName("id")
            .ValueGeneratedNever();

        builder.Property(f => f.OwnerUserId)
            .HasColumnName("owner_user_id")
            .IsRequired();

        builder.Property(f => f.Name)
            .HasColumnName("name")
            .HasMaxLength(120)
            .IsRequired();

        builder.Property(f => f.Enabled)
            .HasColumnName("enabled")
            .IsRequired();

        builder.Property(f => f.DefinitionJson)
            .HasColumnName("definition_json")
            .IsRequired();

        builder.Property(f => f.CreatedAt)
            .HasColumnName("created_at")
            .IsRequired();

        builder.Property(f => f.UpdatedAt)
            .HasColumnName("updated_at")
            .IsRequired();

        // فلو واحد لكل صاحب محل في مرحلة 1
        builder.HasIndex(f => f.OwnerUserId)
            .IsUnique()
            .HasDatabaseName("ux_company_flows_owner_user_id");

        builder.HasOne(f => f.Owner)
            .WithMany()
            .HasForeignKey(f => f.OwnerUserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
