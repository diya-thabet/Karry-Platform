using System;
using Karry.BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Maintenance.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PartIssues : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "part_issues",
                schema: "maintenance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    work_order_id = table.Column<Guid>(type: "uuid", nullable: true),
                    asset_id = table.Column<Guid>(type: "uuid", nullable: false),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    issued_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_part_issues", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_part_issues_tenant_id",
                schema: "maintenance",
                table: "part_issues",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_part_issues_tenant_id_asset_id",
                schema: "maintenance",
                table: "part_issues",
                columns: new[] { "tenant_id", "asset_id" });

            migrationBuilder.CreateIndex(
                name: "ix_part_issues_tenant_id_work_order_id",
                schema: "maintenance",
                table: "part_issues",
                columns: new[] { "tenant_id", "work_order_id" },
                filter: "work_order_id IS NOT NULL");

            migrationBuilder.EnableTenantRls("maintenance", "part_issues");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "part_issues",
                schema: "maintenance");
        }
    }
}
