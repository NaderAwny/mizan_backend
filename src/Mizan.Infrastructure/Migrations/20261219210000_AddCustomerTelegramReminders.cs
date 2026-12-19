using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mizan.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddCustomerTelegramReminders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "collection_reminder_logs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    owner_user_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    contact_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    installment_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    channel = table.Column<int>(type: "int", nullable: false),
                    status = table.Column<int>(type: "int", nullable: false),
                    block_reason = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    message_text = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    due_date = table.Column<DateTime>(type: "datetime2", nullable: true),
                    mode = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    confirmed_by_owner = table.Column<bool>(type: "bit", nullable: false),
                    created_at = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_collection_reminder_logs", x => x.id);
                    table.ForeignKey(
                        name: "FK_collection_reminder_logs_contacts_contact_id",
                        column: x => x.contact_id,
                        principalTable: "contacts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.NoAction);
                    table.ForeignKey(
                        name: "FK_collection_reminder_logs_installments_installment_id",
                        column: x => x.installment_id,
                        principalTable: "installments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_collection_reminder_logs_users_owner_user_id",
                        column: x => x.owner_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "contact_telegram_link_tokens",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    owner_user_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    contact_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    token_hash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    expires_at = table.Column<DateTime>(type: "datetime2", nullable: false),
                    used_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    revoked_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    created_at = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_contact_telegram_link_tokens", x => x.id);
                    table.ForeignKey(
                        name: "FK_contact_telegram_link_tokens_contacts_contact_id",
                        column: x => x.contact_id,
                        principalTable: "contacts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.NoAction);
                    table.ForeignKey(
                        name: "FK_contact_telegram_link_tokens_users_owner_user_id",
                        column: x => x.owner_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "contact_telegram_links",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    owner_user_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    contact_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    chat_id = table.Column<long>(type: "bigint", nullable: false),
                    username = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    consent_granted_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    consent_revoked_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    consent_revoked_reason = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    linked_at = table.Column<DateTime>(type: "datetime2", nullable: false),
                    updated_at = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_contact_telegram_links", x => x.id);
                    table.ForeignKey(
                        name: "FK_contact_telegram_links_contacts_contact_id",
                        column: x => x.contact_id,
                        principalTable: "contacts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.NoAction);
                    table.ForeignKey(
                        name: "FK_contact_telegram_links_users_owner_user_id",
                        column: x => x.owner_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_collection_reminder_logs_contact_id",
                table: "collection_reminder_logs",
                column: "contact_id");

            migrationBuilder.CreateIndex(
                name: "IX_collection_reminder_logs_installment_id",
                table: "collection_reminder_logs",
                column: "installment_id");

            migrationBuilder.CreateIndex(
                name: "ix_collection_reminder_logs_owner_contact_created",
                table: "collection_reminder_logs",
                columns: new[] { "owner_user_id", "contact_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "IX_contact_telegram_link_tokens_contact_id",
                table: "contact_telegram_link_tokens",
                column: "contact_id");

            migrationBuilder.CreateIndex(
                name: "ix_contact_telegram_link_tokens_owner_contact",
                table: "contact_telegram_link_tokens",
                columns: new[] { "owner_user_id", "contact_id" });

            migrationBuilder.CreateIndex(
                name: "ix_contact_telegram_link_tokens_token_hash",
                table: "contact_telegram_link_tokens",
                column: "token_hash");

            migrationBuilder.CreateIndex(
                name: "ix_contact_telegram_links_chat_id",
                table: "contact_telegram_links",
                column: "chat_id");

            migrationBuilder.CreateIndex(
                name: "IX_contact_telegram_links_contact_id",
                table: "contact_telegram_links",
                column: "contact_id");

            migrationBuilder.CreateIndex(
                name: "ix_contact_telegram_links_owner_contact",
                table: "contact_telegram_links",
                columns: new[] { "owner_user_id", "contact_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "collection_reminder_logs");

            migrationBuilder.DropTable(
                name: "contact_telegram_link_tokens");

            migrationBuilder.DropTable(
                name: "contact_telegram_links");
        }
    }
}
