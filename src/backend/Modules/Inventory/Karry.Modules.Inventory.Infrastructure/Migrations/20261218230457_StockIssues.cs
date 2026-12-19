using System;
using Karry.BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Inventory.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class StockIssues : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "stock_issues",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    work_order_id = table.Column<Guid>(type: "uuid", nullable: true),
                    asset_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    lines = table.Column<string>(type: "jsonb", nullable: false),
                    issued_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    issued_by = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stock_issues", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_stock_issues_tenant_id",
                schema: "inventory",
                table: "stock_issues",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_stock_issues_tenant_id_warehouse_id_issued_at",
                schema: "inventory",
                table: "stock_issues",
                columns: new[] { "tenant_id", "warehouse_id", "issued_at" });

            migrationBuilder.CreateIndex(
                name: "ix_stock_issues_tenant_id_work_order_id",
                schema: "inventory",
                table: "stock_issues",
                columns: new[] { "tenant_id", "work_order_id" });

            migrationBuilder.EnableTenantRls("inventory", "stock_issues");
            migrationBuilder.Sql("""
                CREATE TRIGGER stock_issues_no_update_delete BEFORE UPDATE OR DELETE ON inventory.stock_issues
                  FOR EACH ROW EXECUTE FUNCTION inventory.reject_history_change();
                CREATE TRIGGER stock_issues_no_truncate BEFORE TRUNCATE ON inventory.stock_issues
                  FOR EACH STATEMENT EXECUTE FUNCTION inventory.reject_history_change();
                REVOKE UPDATE, DELETE, TRUNCATE ON inventory.stock_issues FROM karry_app;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "stock_issues",
                schema: "inventory");
        }
    }
}
