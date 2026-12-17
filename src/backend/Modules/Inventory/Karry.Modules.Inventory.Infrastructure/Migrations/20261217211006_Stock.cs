using System;
using Karry.BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Inventory.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Stock : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "stocked_since",
                schema: "inventory",
                table: "items",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "goods_receipts",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    year = table.Column<int>(type: "integer", nullable: false),
                    sequence = table.Column<int>(type: "integer", nullable: false),
                    currency = table.Column<string>(type: "text", nullable: false),
                    header = table.Column<string>(type: "jsonb", nullable: false),
                    lines = table.Column<string>(type: "jsonb", nullable: false),
                    posted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    posted_by = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_goods_receipts", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "stock_balances",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    unit = table.Column<string>(type: "text", nullable: false),
                    currency = table.Column<string>(type: "text", nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    value = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stock_balances", x => x.id);
                    table.CheckConstraint("ck_stock_balances_quantity", "quantity >= 0");
                    table.CheckConstraint("ck_stock_balances_value", "value >= 0");
                });

            migrationBuilder.CreateTable(
                name: "stock_entries",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    unit = table.Column<string>(type: "text", nullable: false),
                    value = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    currency = table.Column<string>(type: "text", nullable: false),
                    document_kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    posted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stock_entries", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_goods_receipts_tenant_id",
                schema: "inventory",
                table: "goods_receipts",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_goods_receipts_tenant_id_warehouse_id_posted_at",
                schema: "inventory",
                table: "goods_receipts",
                columns: new[] { "tenant_id", "warehouse_id", "posted_at" });

            migrationBuilder.CreateIndex(
                name: "ix_goods_receipts_tenant_id_year_sequence",
                schema: "inventory",
                table: "goods_receipts",
                columns: new[] { "tenant_id", "year", "sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_stock_balances_tenant_id",
                schema: "inventory",
                table: "stock_balances",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_stock_balances_tenant_id_warehouse_id_item_id",
                schema: "inventory",
                table: "stock_balances",
                columns: new[] { "tenant_id", "warehouse_id", "item_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_stock_entries_tenant_id",
                schema: "inventory",
                table: "stock_entries",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_stock_entries_tenant_id_warehouse_id_item_id_posted_at",
                schema: "inventory",
                table: "stock_entries",
                columns: new[] { "tenant_id", "warehouse_id", "item_id", "posted_at" });

            // Hand-written (reviewed): tenant data; a movement and its receipt are evidence, so both are append-only (ADR-0057).
            migrationBuilder.EnableTenantRls("inventory", "goods_receipts");
            migrationBuilder.EnableTenantRls("inventory", "stock_balances");
            migrationBuilder.EnableTenantRls("inventory", "stock_entries");
            migrationBuilder.Sql("""
                CREATE FUNCTION inventory.reject_history_change() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  RAISE EXCEPTION '%.% is append-only (% refused)', TG_TABLE_SCHEMA, TG_TABLE_NAME, TG_OP USING ERRCODE = '42501';
                END
                $$;
                CREATE TRIGGER stock_entries_no_update_delete BEFORE UPDATE OR DELETE ON inventory.stock_entries
                  FOR EACH ROW EXECUTE FUNCTION inventory.reject_history_change();
                CREATE TRIGGER stock_entries_no_truncate BEFORE TRUNCATE ON inventory.stock_entries
                  FOR EACH STATEMENT EXECUTE FUNCTION inventory.reject_history_change();
                CREATE TRIGGER goods_receipts_no_update_delete BEFORE UPDATE OR DELETE ON inventory.goods_receipts
                  FOR EACH ROW EXECUTE FUNCTION inventory.reject_history_change();
                CREATE TRIGGER goods_receipts_no_truncate BEFORE TRUNCATE ON inventory.goods_receipts
                  FOR EACH STATEMENT EXECUTE FUNCTION inventory.reject_history_change();
                REVOKE UPDATE, DELETE, TRUNCATE ON inventory.stock_entries, inventory.goods_receipts FROM karry_app;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "goods_receipts",
                schema: "inventory");

            migrationBuilder.DropTable(
                name: "stock_balances",
                schema: "inventory");

            migrationBuilder.DropTable(
                name: "stock_entries",
                schema: "inventory");

            migrationBuilder.DropColumn(
                name: "stocked_since",
                schema: "inventory",
                table: "items");

            migrationBuilder.Sql("DROP FUNCTION inventory.reject_history_change();");
        }
    }
}
