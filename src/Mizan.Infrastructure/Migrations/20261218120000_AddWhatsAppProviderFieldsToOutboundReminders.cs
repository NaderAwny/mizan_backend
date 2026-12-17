using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mizan.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddWhatsAppProviderFieldsToOutboundReminders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "provider_message_id",
                table: "outbound_reminders",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "delivered_at",
                table: "outbound_reminders",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "replied_at",
                table: "outbound_reminders",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "failure_reason",
                table: "outbound_reminders",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_outbound_reminders_provider_message_id",
                table: "outbound_reminders",
                column: "provider_message_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_outbound_reminders_provider_message_id",
                table: "outbound_reminders");

            migrationBuilder.DropColumn(
                name: "provider_message_id",
                table: "outbound_reminders");

            migrationBuilder.DropColumn(
                name: "delivered_at",
                table: "outbound_reminders");

            migrationBuilder.DropColumn(
                name: "replied_at",
                table: "outbound_reminders");

            migrationBuilder.DropColumn(
                name: "failure_reason",
                table: "outbound_reminders");
        }
    }
}
