using System;
using Karry.BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Inventory.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class BinMoves : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "bin_moves",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lines = table.Column<string>(type: "jsonb", nullable: false),
                    moved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    moved_by = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bin_moves", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_bin_moves_tenant_id",
                schema: "inventory",
                table: "bin_moves",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_bin_moves_tenant_id_warehouse_id_moved_at",
                schema: "inventory",
                table: "bin_moves",
                columns: new[] { "tenant_id", "warehouse_id", "moved_at" });

            migrationBuilder.EnableTenantRls("inventory", "bin_moves");
            migrationBuilder.Sql("""
                CREATE TRIGGER bin_moves_no_update_delete BEFORE UPDATE OR DELETE ON inventory.bin_moves
                  FOR EACH ROW EXECUTE FUNCTION inventory.reject_history_change();
                CREATE TRIGGER bin_moves_no_truncate BEFORE TRUNCATE ON inventory.bin_moves
                  FOR EACH STATEMENT EXECUTE FUNCTION inventory.reject_history_change();
                REVOKE UPDATE, DELETE, TRUNCATE ON inventory.bin_moves FROM karry_app;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "bin_moves",
                schema: "inventory");
        }
    }
}
