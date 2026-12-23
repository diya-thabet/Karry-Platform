using System;
using Karry.BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Inventory.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class StockReturns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "stock_returns",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    issue_id = table.Column<Guid>(type: "uuid", nullable: false),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    lines = table.Column<string>(type: "jsonb", nullable: false),
                    returned_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    returned_by = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stock_returns", x => x.id);
                    table.ForeignKey(
                        name: "fk_stock_returns_stock_issues_issue_id",
                        column: x => x.issue_id,
                        principalSchema: "inventory",
                        principalTable: "stock_issues",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_stock_returns_issue_id",
                schema: "inventory",
                table: "stock_returns",
                column: "issue_id");

            migrationBuilder.CreateIndex(
                name: "ix_stock_returns_tenant_id",
                schema: "inventory",
                table: "stock_returns",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_stock_returns_tenant_id_issue_id",
                schema: "inventory",
                table: "stock_returns",
                columns: new[] { "tenant_id", "issue_id" });

            migrationBuilder.CreateIndex(
                name: "ix_stock_returns_tenant_id_warehouse_id_returned_at",
                schema: "inventory",
                table: "stock_returns",
                columns: new[] { "tenant_id", "warehouse_id", "returned_at" });

            migrationBuilder.EnableTenantRls("inventory", "stock_returns");
            migrationBuilder.Sql("""
                CREATE TRIGGER stock_returns_no_update_delete BEFORE UPDATE OR DELETE ON inventory.stock_returns
                  FOR EACH ROW EXECUTE FUNCTION inventory.reject_history_change();
                CREATE TRIGGER stock_returns_no_truncate BEFORE TRUNCATE ON inventory.stock_returns
                  FOR EACH STATEMENT EXECUTE FUNCTION inventory.reject_history_change();
                REVOKE UPDATE, DELETE, TRUNCATE ON inventory.stock_returns FROM karry_app;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "stock_returns",
                schema: "inventory");
        }
    }
}
