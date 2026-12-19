using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mizan.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddRaasV2TeamTelegram : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // SQL خام محمي بتحقق وجود بدل CreateTable: أول تشغيل على السيرفر
            // عمل agent_approvals وagent_settings وبعدين وقع بخطأ 1785
            // (multiple cascade paths) عند collection_promises، فالـ migration
            // ما اتسجلتش وإعادة التشغيل لازم تكمل فوق الجدولين الموجودين
            // من غير ما تمس بياناتهم. وعلاقة العميل هنا NO ACTION بدل
            // SET NULL لنفس سبب 1785 (حذف صاحب المحل بيكاسكيد لعملائه).
            migrationBuilder.Sql(@"
-- إصلاح 1785 + إعادة تشغيل آمنة: أول محاولة عملت agent_approvals و
-- agent_settings وبعدين وقعت عند collection_promises (multiple cascade
-- paths) فالـ migration ما اتسجلتش. كل إنشاء هنا محمي بتحقق وجود،
-- فإعادة التشغيل على قاعدة فيها الجدولين بتكمل من غير ما تمس بيانات.
-- علاقة العميل في collection_promises بقت NO ACTION (ClientSetNull في
-- الموديل) بدل SET NULL، لأن حذف صاحب المحل بيكاسكيد لعملائه أصلاً.

IF OBJECT_ID(N'[agent_approvals]', N'U') IS NULL
BEGIN
    CREATE TABLE [agent_approvals] (
        [id] uniqueidentifier NOT NULL,
        [owner_user_id] uniqueidentifier NOT NULL,
        [source] nvarchar(50) NOT NULL,
        [summary] nvarchar(1000) NOT NULL,
        [payload_json] nvarchar(max) NULL,
        [status] int NOT NULL,
        [decided_by_chat_id] bigint NULL,
        [decided_at] datetime2 NULL,
        [created_at] datetime2 NOT NULL,
        [updated_at] datetime2 NOT NULL,
        CONSTRAINT [PK_agent_approvals] PRIMARY KEY ([id]),
        CONSTRAINT [FK_agent_approvals_users_owner_user_id] FOREIGN KEY ([owner_user_id]) REFERENCES [users] ([id]) ON DELETE CASCADE
    );
END;

IF OBJECT_ID(N'[agent_settings]', N'U') IS NULL
BEGIN
    CREATE TABLE [agent_settings] (
        [id] uniqueidentifier NOT NULL,
        [owner_user_id] uniqueidentifier NOT NULL,
        [mode] int NOT NULL,
        [max_postpone_days] int NOT NULL,
        [max_discount_percent] decimal(5,2) NOT NULL,
        [do_not_contact_json] nvarchar(max) NOT NULL,
        [created_at] datetime2 NOT NULL,
        [updated_at] datetime2 NOT NULL,
        CONSTRAINT [PK_agent_settings] PRIMARY KEY ([id]),
        CONSTRAINT [FK_agent_settings_users_owner_user_id] FOREIGN KEY ([owner_user_id]) REFERENCES [users] ([id]) ON DELETE CASCADE
    );
END;

IF OBJECT_ID(N'[collection_promises]', N'U') IS NULL
BEGIN
    CREATE TABLE [collection_promises] (
        [id] uniqueidentifier NOT NULL,
        [owner_user_id] uniqueidentifier NOT NULL,
        [contact_id] uniqueidentifier NULL,
        [contact_name] nvarchar(100) NOT NULL,
        [phone_number] nvarchar(20) NULL,
        [installment_id] uniqueidentifier NULL,
        [amount] decimal(18,2) NOT NULL,
        [promised_date] datetime2 NOT NULL,
        [status] int NOT NULL,
        [note] nvarchar(500) NULL,
        [created_at] datetime2 NOT NULL,
        [updated_at] datetime2 NOT NULL,
        CONSTRAINT [PK_collection_promises] PRIMARY KEY ([id]),
        CONSTRAINT [FK_collection_promises_contacts_contact_id] FOREIGN KEY ([contact_id]) REFERENCES [contacts] ([id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_collection_promises_installments_installment_id] FOREIGN KEY ([installment_id]) REFERENCES [installments] ([id]) ON DELETE SET NULL,
        CONSTRAINT [FK_collection_promises_users_owner_user_id] FOREIGN KEY ([owner_user_id]) REFERENCES [users] ([id]) ON DELETE CASCADE
    );
END;

IF OBJECT_ID(N'[telegram_link_codes]', N'U') IS NULL
BEGIN
    CREATE TABLE [telegram_link_codes] (
        [id] uniqueidentifier NOT NULL,
        [owner_user_id] uniqueidentifier NOT NULL,
        [code_hash] nvarchar(64) NOT NULL,
        [expires_at] datetime2 NOT NULL,
        [used_at] datetime2 NULL,
        [created_at] datetime2 NOT NULL,
        CONSTRAINT [PK_telegram_link_codes] PRIMARY KEY ([id]),
        CONSTRAINT [FK_telegram_link_codes_users_owner_user_id] FOREIGN KEY ([owner_user_id]) REFERENCES [users] ([id]) ON DELETE CASCADE
    );
END;

IF OBJECT_ID(N'[telegram_links]', N'U') IS NULL
BEGIN
    CREATE TABLE [telegram_links] (
        [id] uniqueidentifier NOT NULL,
        [owner_user_id] uniqueidentifier NOT NULL,
        [chat_id] bigint NOT NULL,
        [username] nvarchar(100) NULL,
        [linked_at] datetime2 NOT NULL,
        [updated_at] datetime2 NOT NULL,
        CONSTRAINT [PK_telegram_links] PRIMARY KEY ([id]),
        CONSTRAINT [FK_telegram_links_users_owner_user_id] FOREIGN KEY ([owner_user_id]) REFERENCES [users] ([id]) ON DELETE CASCADE
    );
END;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_agent_approvals_owner_status' AND object_id = OBJECT_ID(N'[agent_approvals]'))
    CREATE INDEX [ix_agent_approvals_owner_status] ON [agent_approvals] ([owner_user_id], [status]);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_agent_settings_owner_user_id' AND object_id = OBJECT_ID(N'[agent_settings]'))
    CREATE UNIQUE INDEX [ix_agent_settings_owner_user_id] ON [agent_settings] ([owner_user_id]);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_collection_promises_contact_id' AND object_id = OBJECT_ID(N'[collection_promises]'))
    CREATE INDEX [IX_collection_promises_contact_id] ON [collection_promises] ([contact_id]);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_collection_promises_installment_id' AND object_id = OBJECT_ID(N'[collection_promises]'))
    CREATE INDEX [IX_collection_promises_installment_id] ON [collection_promises] ([installment_id]);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_collection_promises_owner_created' AND object_id = OBJECT_ID(N'[collection_promises]'))
    CREATE INDEX [ix_collection_promises_owner_created] ON [collection_promises] ([owner_user_id], [created_at]);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_telegram_link_codes_code_hash' AND object_id = OBJECT_ID(N'[telegram_link_codes]'))
    CREATE INDEX [ix_telegram_link_codes_code_hash] ON [telegram_link_codes] ([code_hash]);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_telegram_link_codes_owner_user_id' AND object_id = OBJECT_ID(N'[telegram_link_codes]'))
    CREATE INDEX [ix_telegram_link_codes_owner_user_id] ON [telegram_link_codes] ([owner_user_id]);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_telegram_links_chat_id' AND object_id = OBJECT_ID(N'[telegram_links]'))
    CREATE UNIQUE INDEX [ix_telegram_links_chat_id] ON [telegram_links] ([chat_id]);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'ix_telegram_links_owner_user_id' AND object_id = OBJECT_ID(N'[telegram_links]'))
    CREATE UNIQUE INDEX [ix_telegram_links_owner_user_id] ON [telegram_links] ([owner_user_id]);
");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "agent_approvals");

            migrationBuilder.DropTable(
                name: "agent_settings");

            migrationBuilder.DropTable(
                name: "collection_promises");

            migrationBuilder.DropTable(
                name: "telegram_link_codes");

            migrationBuilder.DropTable(
                name: "telegram_links");
        }
    }
}
