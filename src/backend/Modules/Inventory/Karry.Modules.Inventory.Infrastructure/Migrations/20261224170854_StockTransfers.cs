using System;
using Karry.BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Inventory.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class StockTransfers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "stock_transfers",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    from_id = table.Column<Guid>(type: "uuid", nullable: false),
                    to_id = table.Column<Guid>(type: "uuid", nullable: false),
                    year = table.Column<int>(type: "integer", nullable: false),
                    sequence = table.Column<int>(type: "integer", nullable: false),
                    header = table.Column<string>(type: "jsonb", nullable: false),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    lines = table.Column<string>(type: "jsonb", nullable: false),
                    status = table.Column<int>(type: "integer", nullable: false),
                    prepared_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    prepared_by = table.Column<string>(type: "text", nullable: true),
                    cancelled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cancelled_by = table.Column<string>(type: "text", nullable: true),
                    dispatched_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    dispatched_by = table.Column<string>(type: "text", nullable: true),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    received_by = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stock_transfers", x => x.id);
                    table.CheckConstraint("ck_stock_transfers_stores", "from_id <> to_id");
                });

            migrationBuilder.CreateTable(
                name: "transit_entries",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    transfer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line = table.Column<int>(type: "integer", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    unit = table.Column<string>(type: "text", nullable: false),
                    value = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    currency = table.Column<string>(type: "text", nullable: false),
                    lot = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    serial = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    posted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_transit_entries", x => x.id);
                    table.ForeignKey(
                        name: "fk_transit_entries_stock_transfers_transfer_id",
                        column: x => x.transfer_id,
                        principalSchema: "inventory",
                        principalTable: "stock_transfers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_stock_transfers_tenant_id",
                schema: "inventory",
                table: "stock_transfers",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_stock_transfers_tenant_id_from_id_status",
                schema: "inventory",
                table: "stock_transfers",
                columns: new[] { "tenant_id", "from_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_stock_transfers_tenant_id_to_id_status",
                schema: "inventory",
                table: "stock_transfers",
                columns: new[] { "tenant_id", "to_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_stock_transfers_tenant_id_year_sequence",
                schema: "inventory",
                table: "stock_transfers",
                columns: new[] { "tenant_id", "year", "sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_transit_entries_tenant_id",
                schema: "inventory",
                table: "transit_entries",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_transit_entries_tenant_id_item_id_serial",
                schema: "inventory",
                table: "transit_entries",
                columns: new[] { "tenant_id", "item_id", "serial" });

            migrationBuilder.CreateIndex(
                name: "ix_transit_entries_tenant_id_transfer_id_line",
                schema: "inventory",
                table: "transit_entries",
                columns: new[] { "tenant_id", "transfer_id", "line" });

            migrationBuilder.CreateIndex(
                name: "ix_transit_entries_transfer_id",
                schema: "inventory",
                table: "transit_entries",
                column: "transfer_id");

            migrationBuilder.EnableTenantRls("inventory", "stock_transfers");
            migrationBuilder.EnableTenantRls("inventory", "transit_entries");
            migrationBuilder.Sql("""
                CREATE TRIGGER transit_entries_no_update_delete BEFORE UPDATE OR DELETE ON inventory.transit_entries
                  FOR EACH ROW EXECUTE FUNCTION inventory.reject_history_change();
                CREATE TRIGGER transit_entries_no_truncate BEFORE TRUNCATE ON inventory.transit_entries
                  FOR EACH STATEMENT EXECUTE FUNCTION inventory.reject_history_change();
                REVOKE UPDATE, DELETE, TRUNCATE ON inventory.transit_entries FROM karry_app;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "transit_entries",
                schema: "inventory");

            migrationBuilder.DropTable(
                name: "stock_transfers",
                schema: "inventory");
        }
    }
}
