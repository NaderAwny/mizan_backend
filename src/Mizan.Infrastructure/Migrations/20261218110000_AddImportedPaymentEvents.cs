using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mizan.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddImportedPaymentEvents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "external_reference",
                table: "transactions",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "imported_payment_events",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    owner_user_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    provider = table.Column<int>(type: "int", nullable: false),
                    amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    direction = table.Column<int>(type: "int", nullable: false),
                    sender_name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    sender_phone = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                    external_reference = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    occurred_at = table.Column<DateTime>(type: "datetime2", nullable: false),
                    confidence = table.Column<decimal>(type: "decimal(5,4)", precision: 5, scale: 4, nullable: true),
                    status = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                    transaction_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    contact_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    installment_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    confirmed_at = table.Column<DateTime>(type: "datetime2", nullable: true),
                    created_at = table.Column<DateTime>(type: "datetime2", nullable: false),
                    updated_at = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_imported_payment_events", x => x.id);
                    table.ForeignKey(
                        name: "FK_imported_payment_events_contacts_contact_id",
                        column: x => x.contact_id,
                        principalTable: "contacts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_imported_payment_events_installments_installment_id",
                        column: x => x.installment_id,
                        principalTable: "installments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_imported_payment_events_transactions_transaction_id",
                        column: x => x.transaction_id,
                        principalTable: "transactions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_imported_payment_events_users_owner_user_id",
                        column: x => x.owner_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_imported_payment_events_contact_id",
                table: "imported_payment_events",
                column: "contact_id");

            migrationBuilder.CreateIndex(
                name: "IX_imported_payment_events_installment_id",
                table: "imported_payment_events",
                column: "installment_id");

            migrationBuilder.CreateIndex(
                name: "IX_imported_payment_events_owner_user_id_external_reference",
                table: "imported_payment_events",
                columns: new[] { "owner_user_id", "external_reference" },
                unique: true,
                filter: "[external_reference] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_imported_payment_events_owner_user_id_status_occurred_at",
                table: "imported_payment_events",
                columns: new[] { "owner_user_id", "status", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "IX_imported_payment_events_transaction_id",
                table: "imported_payment_events",
                column: "transaction_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "imported_payment_events");

            migrationBuilder.DropColumn(
                name: "external_reference",
                table: "transactions");
        }
    }
}
