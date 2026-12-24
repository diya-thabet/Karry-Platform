using System;
using Karry.BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Inventory.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class SignedDeliveries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "signed_delivery_id",
                schema: "inventory",
                table: "goods_receipts",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "signed_deliveries",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    supplier = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    reference = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    lines = table.Column<string>(type: "jsonb", nullable: false),
                    signed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    signer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    envelope_id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    command_id = table.Column<Guid>(type: "uuid", nullable: false),
                    record_hash = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    flags = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_signed_deliveries", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "waiting_deliveries",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<int>(type: "integer", nullable: false),
                    opened_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    settled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    settled_by = table.Column<string>(type: "text", nullable: true),
                    receipt_id = table.Column<Guid>(type: "uuid", nullable: true),
                    closed_for = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_waiting_deliveries", x => x.id);
                    table.ForeignKey(
                        name: "fk_waiting_deliveries_signed_deliveries_id",
                        column: x => x.id,
                        principalSchema: "inventory",
                        principalTable: "signed_deliveries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_goods_receipts_signed_delivery_id",
                schema: "inventory",
                table: "goods_receipts",
                column: "signed_delivery_id");

            migrationBuilder.CreateIndex(
                name: "ix_goods_receipts_tenant_id_signed_delivery_id",
                schema: "inventory",
                table: "goods_receipts",
                columns: new[] { "tenant_id", "signed_delivery_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_signed_deliveries_tenant_id",
                schema: "inventory",
                table: "signed_deliveries",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_signed_deliveries_tenant_id_warehouse_id_signed_at",
                schema: "inventory",
                table: "signed_deliveries",
                columns: new[] { "tenant_id", "warehouse_id", "signed_at" });

            migrationBuilder.CreateIndex(
                name: "ix_waiting_deliveries_tenant_id",
                schema: "inventory",
                table: "waiting_deliveries",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_waiting_deliveries_tenant_id_warehouse_id_status",
                schema: "inventory",
                table: "waiting_deliveries",
                columns: new[] { "tenant_id", "warehouse_id", "status" });

            migrationBuilder.AddForeignKey(
                name: "fk_goods_receipts_signed_deliveries_signed_delivery_id",
                schema: "inventory",
                table: "goods_receipts",
                column: "signed_delivery_id",
                principalSchema: "inventory",
                principalTable: "signed_deliveries",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.EnableTenantRls("inventory", "signed_deliveries");
            migrationBuilder.EnableTenantRls("inventory", "waiting_deliveries");
            migrationBuilder.Sql("""
                CREATE TRIGGER signed_deliveries_no_update_delete BEFORE UPDATE OR DELETE ON inventory.signed_deliveries
                  FOR EACH ROW EXECUTE FUNCTION inventory.reject_history_change();
                CREATE TRIGGER signed_deliveries_no_truncate BEFORE TRUNCATE ON inventory.signed_deliveries
                  FOR EACH STATEMENT EXECUTE FUNCTION inventory.reject_history_change();
                REVOKE UPDATE, DELETE, TRUNCATE ON inventory.signed_deliveries FROM karry_app;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_goods_receipts_signed_deliveries_signed_delivery_id",
                schema: "inventory",
                table: "goods_receipts");

            migrationBuilder.DropTable(
                name: "waiting_deliveries",
                schema: "inventory");

            migrationBuilder.DropTable(
                name: "signed_deliveries",
                schema: "inventory");

            migrationBuilder.DropIndex(
                name: "ix_goods_receipts_signed_delivery_id",
                schema: "inventory",
                table: "goods_receipts");

            migrationBuilder.DropIndex(
                name: "ix_goods_receipts_tenant_id_signed_delivery_id",
                schema: "inventory",
                table: "goods_receipts");

            migrationBuilder.DropColumn(
                name: "signed_delivery_id",
                schema: "inventory",
                table: "goods_receipts");
        }
    }
}
