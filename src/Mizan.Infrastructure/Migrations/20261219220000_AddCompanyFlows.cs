using System;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Mizan.Infrastructure.Persistence;

#nullable disable

namespace Mizan.Infrastructure.Migrations
{
    /// <summary>
    /// مرحلة 1 شركة ميزان: جدول فلو الشركة.
    /// ملحوظة: كُتبت يدويًا لعدم توفر dotnet في بيئة التنفيذ؛
    /// يُفضّل إعادة توليدها بـ dotnet ef migrations على جهاز التطوير
    /// لتحديث الـ Designer والـ ModelSnapshot قبل النشر.
    /// </summary>
    [DbContext(typeof(MizanDbContext))]
    [Migration("20261219220000_AddCompanyFlows")]
    public partial class AddCompanyFlows : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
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

            migrationBuilder.CreateIndex(
                name: "ux_company_flows_owner_user_id",
                table: "company_flows",
                column: "owner_user_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "company_flows");
        }
    }
}
