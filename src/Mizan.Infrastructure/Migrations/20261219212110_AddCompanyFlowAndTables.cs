using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mizan.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddCompanyFlowAndTables : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "company_activities",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    owner_user_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    type = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: false),
                    title = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    message = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    contact_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    installment_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    amount = table.Column<decimal>(type: "decimal(18,2)", nullable: true),
                    dedupe_key = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    created_at = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_company_activities", x => x.id);
                    table.ForeignKey(
                        name: "FK_company_activities_users_owner_user_id",
                        column: x => x.owner_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "company_approvals",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    owner_user_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    type = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    contact_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    contact_name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    installment_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    amount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    channel = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                    sender_name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    reference = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    note = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    created_at = table.Column<DateTime>(type: "datetime2", nullable: false),
                    decided_at = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_company_approvals", x => x.id);
                    table.ForeignKey(
                        name: "FK_company_approvals_users_owner_user_id",
                        column: x => x.owner_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "company_flows",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    owner_user_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    enabled = table.Column<bool>(type: "bit", nullable: false),
                    definition_json = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    created_at = table.Column<DateTime>(type: "datetime2", nullable: false),
                    updated_at = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_company_flows", x => x.id);
                    table.ForeignKey(
                        name: "FK_company_flows_users_owner_user_id",
                        column: x => x.owner_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "company_suggestion_states",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    owner_user_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    suggestion_key = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    created_at = table.Column<DateTime>(type: "datetime2", nullable: false),
                    updated_at = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_company_suggestion_states", x => x.id);
                    table.ForeignKey(
                        name: "FK_company_suggestion_states_users_owner_user_id",
                        column: x => x.owner_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "company_telegram_links",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    owner_user_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    contact_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    chat_id = table.Column<long>(type: "bigint", nullable: true),
                    code_hash = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    code_expires_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    consent_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    opted_out_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    created_at = table.Column<DateTime>(type: "datetime2", nullable: false),
                    updated_at = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_company_telegram_links", x => x.id);
                    table.ForeignKey(
                        name: "FK_company_telegram_links_users_owner_user_id",
                        column: x => x.owner_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "customer_card_links",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    owner_user_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    contact_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    token_hash = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    expires_at = table.Column<DateTime>(type: "datetime2", nullable: false),
                    revoked_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    consent_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    opted_out_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    last_used_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    created_at = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_customer_card_links", x => x.id);
                    table.ForeignKey(
                        name: "FK_customer_card_links_users_owner_user_id",
                        column: x => x.owner_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "customer_promises",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    owner_user_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    contact_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    installment_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    promised_date = table.Column<DateTime>(type: "datetime2", nullable: false),
                    status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    source = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: false),
                    note = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    created_at = table.Column<DateTime>(type: "datetime2", nullable: false),
                    updated_at = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_customer_promises", x => x.id);
                    table.ForeignKey(
                        name: "FK_customer_promises_users_owner_user_id",
                        column: x => x.owner_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "customer_card_push_subscriptions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    link_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    endpoint = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    p256dh = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    auth = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    failure_count = table.Column<int>(type: "int", nullable: false),
                    last_success_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    created_at = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_customer_card_push_subscriptions", x => x.id);
                    table.ForeignKey(
                        name: "FK_customer_card_push_subscriptions_customer_card_links_link_id",
                        column: x => x.link_id,
                        principalTable: "customer_card_links",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_company_activities_owner_user_id_created_at",
                table: "company_activities",
                columns: new[] { "owner_user_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "IX_company_activities_owner_user_id_dedupe_key",
                table: "company_activities",
                columns: new[] { "owner_user_id", "dedupe_key" });

            migrationBuilder.CreateIndex(
                name: "IX_company_approvals_owner_user_id_status_created_at",
                table: "company_approvals",
                columns: new[] { "owner_user_id", "status", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ux_company_flows_owner_user_id",
                table: "company_flows",
                column: "owner_user_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_company_suggestion_states_owner_user_id_suggestion_key",
                table: "company_suggestion_states",
                columns: new[] { "owner_user_id", "suggestion_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_company_telegram_links_chat_id",
                table: "company_telegram_links",
                column: "chat_id");

            migrationBuilder.CreateIndex(
                name: "IX_company_telegram_links_code_hash",
                table: "company_telegram_links",
                column: "code_hash");

            migrationBuilder.CreateIndex(
                name: "IX_company_telegram_links_owner_user_id_contact_id",
                table: "company_telegram_links",
                columns: new[] { "owner_user_id", "contact_id" },
                unique: true,
                filter: "[contact_id] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_customer_card_links_owner_user_id_contact_id",
                table: "customer_card_links",
                columns: new[] { "owner_user_id", "contact_id" });

            migrationBuilder.CreateIndex(
                name: "IX_customer_card_links_token_hash",
                table: "customer_card_links",
                column: "token_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_customer_card_push_subscriptions_link_id_endpoint",
                table: "customer_card_push_subscriptions",
                columns: new[] { "link_id", "endpoint" });

            migrationBuilder.CreateIndex(
                name: "IX_customer_promises_owner_user_id_status_promised_date",
                table: "customer_promises",
                columns: new[] { "owner_user_id", "status", "promised_date" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "company_activities");

            migrationBuilder.DropTable(
                name: "company_approvals");

            migrationBuilder.DropTable(
                name: "company_flows");

            migrationBuilder.DropTable(
                name: "company_suggestion_states");

            migrationBuilder.DropTable(
                name: "company_telegram_links");

            migrationBuilder.DropTable(
                name: "customer_card_push_subscriptions");

            migrationBuilder.DropTable(
                name: "customer_promises");

            migrationBuilder.DropTable(
                name: "customer_card_links");
        }
    }
}
