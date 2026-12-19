using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Mizan.Core.Entities;

namespace Mizan.Infrastructure.Persistence.Configurations;

public class CompanyActivityConfiguration : IEntityTypeConfiguration<CompanyActivity>
{
    public void Configure(EntityTypeBuilder<CompanyActivity> builder)
    {
        builder.ToTable("company_activities");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.OwnerUserId).HasColumnName("owner_user_id").IsRequired();
        builder.Property(x => x.Type).HasColumnName("type").HasMaxLength(60).IsRequired();
        builder.Property(x => x.Title).HasColumnName("title").HasMaxLength(200).IsRequired();
        builder.Property(x => x.Message).HasColumnName("message").HasMaxLength(1000).IsRequired();
        builder.Property(x => x.ContactId).HasColumnName("contact_id");
        builder.Property(x => x.InstallmentId).HasColumnName("installment_id");
        builder.Property(x => x.Amount).HasColumnName("amount").HasColumnType("decimal(18,2)");
        builder.Property(x => x.DedupeKey).HasColumnName("dedupe_key").HasMaxLength(200);
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.HasIndex(x => new { x.OwnerUserId, x.CreatedAt });
        builder.HasIndex(x => new { x.OwnerUserId, x.DedupeKey });
        builder.HasOne(x => x.Owner).WithMany().HasForeignKey(x => x.OwnerUserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class CompanyApprovalConfiguration : IEntityTypeConfiguration<CompanyApproval>
{
    public void Configure(EntityTypeBuilder<CompanyApproval> builder)
    {
        builder.ToTable("company_approvals");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.OwnerUserId).HasColumnName("owner_user_id").IsRequired();
        builder.Property(x => x.Type).HasColumnName("type").HasMaxLength(40).IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(20).IsRequired();
        builder.Property(x => x.ContactId).HasColumnName("contact_id");
        builder.Property(x => x.ContactName).HasColumnName("contact_name").HasMaxLength(200).IsRequired();
        builder.Property(x => x.InstallmentId).HasColumnName("installment_id");
        builder.Property(x => x.Amount).HasColumnName("amount").HasColumnType("decimal(18,2)").IsRequired();
        builder.Property(x => x.Channel).HasColumnName("channel").HasMaxLength(40);
        builder.Property(x => x.SenderName).HasColumnName("sender_name").HasMaxLength(200);
        builder.Property(x => x.Reference).HasColumnName("reference").HasMaxLength(200);
        builder.Property(x => x.Note).HasColumnName("note").HasMaxLength(500);
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(x => x.DecidedAt).HasColumnName("decided_at");
        builder.HasIndex(x => new { x.OwnerUserId, x.Status, x.CreatedAt });
        builder.HasOne(x => x.Owner).WithMany().HasForeignKey(x => x.OwnerUserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class CustomerPromiseConfiguration : IEntityTypeConfiguration<CustomerPromise>
{
    public void Configure(EntityTypeBuilder<CustomerPromise> builder)
    {
        builder.ToTable("customer_promises");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.OwnerUserId).HasColumnName("owner_user_id").IsRequired();
        builder.Property(x => x.ContactId).HasColumnName("contact_id").IsRequired();
        builder.Property(x => x.InstallmentId).HasColumnName("installment_id");
        builder.Property(x => x.PromisedDate).HasColumnName("promised_date").IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(20).IsRequired();
        builder.Property(x => x.Source).HasColumnName("source").HasMaxLength(60).IsRequired();
        builder.Property(x => x.Note).HasColumnName("note").HasMaxLength(500);
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").IsRequired();
        builder.HasIndex(x => new { x.OwnerUserId, x.Status, x.PromisedDate });
        builder.HasOne(x => x.Owner).WithMany().HasForeignKey(x => x.OwnerUserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class CustomerCardLinkConfiguration : IEntityTypeConfiguration<CustomerCardLink>
{
    public void Configure(EntityTypeBuilder<CustomerCardLink> builder)
    {
        builder.ToTable("customer_card_links");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.OwnerUserId).HasColumnName("owner_user_id").IsRequired();
        builder.Property(x => x.ContactId).HasColumnName("contact_id").IsRequired();
        builder.Property(x => x.TokenHash).HasColumnName("token_hash").HasMaxLength(128).IsRequired();
        builder.Property(x => x.ExpiresAt).HasColumnName("expires_at").IsRequired();
        builder.Property(x => x.RevokedAt).HasColumnName("revoked_at");
        builder.Property(x => x.ConsentAt).HasColumnName("consent_at");
        builder.Property(x => x.OptedOutAt).HasColumnName("opted_out_at");
        builder.Property(x => x.LastUsedAt).HasColumnName("last_used_at");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.HasIndex(x => x.TokenHash).IsUnique();
        builder.HasIndex(x => new { x.OwnerUserId, x.ContactId });
        builder.HasOne(x => x.Owner).WithMany().HasForeignKey(x => x.OwnerUserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class CustomerCardPushSubscriptionConfiguration : IEntityTypeConfiguration<CustomerCardPushSubscription>
{
    public void Configure(EntityTypeBuilder<CustomerCardPushSubscription> builder)
    {
        builder.ToTable("customer_card_push_subscriptions");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.LinkId).HasColumnName("link_id").IsRequired();
        builder.Property(x => x.Endpoint).HasColumnName("endpoint").HasMaxLength(1000).IsRequired();
        builder.Property(x => x.P256dh).HasColumnName("p256dh").HasMaxLength(500).IsRequired();
        builder.Property(x => x.Auth).HasColumnName("auth").HasMaxLength(500).IsRequired();
        builder.Property(x => x.FailureCount).HasColumnName("failure_count").IsRequired();
        builder.Property(x => x.LastSuccessAt).HasColumnName("last_success_at");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.HasIndex(x => new { x.LinkId, x.Endpoint });
        builder.HasOne<CustomerCardLink>().WithMany().HasForeignKey(x => x.LinkId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class TelegramLinkConfiguration : IEntityTypeConfiguration<TelegramLink>
{
    public void Configure(EntityTypeBuilder<TelegramLink> builder)
    {
        builder.ToTable("company_telegram_links");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.OwnerUserId).HasColumnName("owner_user_id").IsRequired();
        builder.Property(x => x.ContactId).HasColumnName("contact_id");
        builder.Property(x => x.ChatId).HasColumnName("chat_id");
        builder.Property(x => x.CodeHash).HasColumnName("code_hash").HasMaxLength(128);
        builder.Property(x => x.CodeExpiresAt).HasColumnName("code_expires_at");
        builder.Property(x => x.ConsentAt).HasColumnName("consent_at");
        builder.Property(x => x.OptedOutAt).HasColumnName("opted_out_at");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").IsRequired();
        builder.HasIndex(x => x.CodeHash);
        builder.HasIndex(x => x.ChatId);
        builder.HasIndex(x => new { x.OwnerUserId, x.ContactId }).IsUnique();
        builder.HasOne(x => x.Owner).WithMany().HasForeignKey(x => x.OwnerUserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class CompanySuggestionStateConfiguration : IEntityTypeConfiguration<CompanySuggestionState>
{
    public void Configure(EntityTypeBuilder<CompanySuggestionState> builder)
    {
        builder.ToTable("company_suggestion_states");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.OwnerUserId).HasColumnName("owner_user_id").IsRequired();
        builder.Property(x => x.SuggestionKey).HasColumnName("suggestion_key").HasMaxLength(80).IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(20).IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").IsRequired();
        builder.HasIndex(x => new { x.OwnerUserId, x.SuggestionKey }).IsUnique();
        builder.HasOne(x => x.Owner).WithMany().HasForeignKey(x => x.OwnerUserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
