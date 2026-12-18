using System;
using Karry.BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Inventory.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Batches : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "lot",
                schema: "inventory",
                table: "stock_entries",
                type: "character varying(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "serial",
                schema: "inventory",
                table: "stock_entries",
                type: "character varying(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "stock_lots",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lot = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stock_lots", x => x.id);
                    table.CheckConstraint("ck_stock_lots_quantity", "quantity >= 0");
                });

            migrationBuilder.CreateTable(
                name: "stock_serials",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    serial = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stock_serials", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_stock_lots_tenant_id",
                schema: "inventory",
                table: "stock_lots",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_stock_lots_tenant_id_warehouse_id_item_id_lot",
                schema: "inventory",
                table: "stock_lots",
                columns: new[] { "tenant_id", "warehouse_id", "item_id", "lot" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_stock_serials_tenant_id",
                schema: "inventory",
                table: "stock_serials",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_stock_serials_tenant_id_item_id_serial",
                schema: "inventory",
                table: "stock_serials",
                columns: new[] { "tenant_id", "item_id", "serial" },
                unique: true);

            // Hand-written (reviewed): tenant data. Columns added to the append-only entries stay empty for older rows.
            migrationBuilder.EnableTenantRls("inventory", "stock_lots");
            migrationBuilder.EnableTenantRls("inventory", "stock_serials");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "stock_lots",
                schema: "inventory");

            migrationBuilder.DropTable(
                name: "stock_serials",
                schema: "inventory");

            migrationBuilder.DropColumn(
                name: "lot",
                schema: "inventory",
                table: "stock_entries");

            migrationBuilder.DropColumn(
                name: "serial",
                schema: "inventory",
                table: "stock_entries");
        }
    }
}
