using System;
using Karry.BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Inventory.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class WornParts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "worn_parts",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    work_order_id = table.Column<Guid>(type: "uuid", nullable: true),
                    asset_id = table.Column<Guid>(type: "uuid", nullable: false),
                    note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    lines = table.Column<string>(type: "jsonb", nullable: false),
                    taken_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    taken_by = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_worn_parts", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_worn_parts_tenant_id",
                schema: "inventory",
                table: "worn_parts",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_worn_parts_tenant_id_warehouse_id_taken_at",
                schema: "inventory",
                table: "worn_parts",
                columns: new[] { "tenant_id", "warehouse_id", "taken_at" });

            migrationBuilder.EnableTenantRls("inventory", "worn_parts");
            migrationBuilder.Sql("""
                CREATE TRIGGER worn_parts_no_update_delete BEFORE UPDATE OR DELETE ON inventory.worn_parts
                  FOR EACH ROW EXECUTE FUNCTION inventory.reject_history_change();
                CREATE TRIGGER worn_parts_no_truncate BEFORE TRUNCATE ON inventory.worn_parts
                  FOR EACH STATEMENT EXECUTE FUNCTION inventory.reject_history_change();
                REVOKE UPDATE, DELETE, TRUNCATE ON inventory.worn_parts FROM karry_app;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "worn_parts",
                schema: "inventory");
        }
    }
}
