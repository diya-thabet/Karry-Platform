using System;
using Karry.BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Inventory.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Bins : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "bin_id",
                schema: "inventory",
                table: "stock_serials",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "bin_id",
                schema: "inventory",
                table: "stock_entries",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "bins",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    status = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bins", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "stock_placements",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bin_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lot = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stock_placements", x => x.id);
                    table.CheckConstraint("ck_stock_placements_quantity", "quantity >= 0");
                });

            migrationBuilder.CreateIndex(
                name: "ix_bins_tenant_id",
                schema: "inventory",
                table: "bins",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_bins_tenant_id_warehouse_id_code",
                schema: "inventory",
                table: "bins",
                columns: new[] { "tenant_id", "warehouse_id", "code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_stock_placements_tenant_id",
                schema: "inventory",
                table: "stock_placements",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_stock_placements_tenant_id_warehouse_id_item_id_bin_id_lot",
                schema: "inventory",
                table: "stock_placements",
                columns: new[] { "tenant_id", "warehouse_id", "item_id", "bin_id", "lot" },
                unique: true);

            // Hand-written (reviewed): tenant data. Columns added to the append-only entries stay empty for older rows.
            migrationBuilder.EnableTenantRls("inventory", "bins");
            migrationBuilder.EnableTenantRls("inventory", "stock_placements");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "bins",
                schema: "inventory");

            migrationBuilder.DropTable(
                name: "stock_placements",
                schema: "inventory");

            migrationBuilder.DropColumn(
                name: "bin_id",
                schema: "inventory",
                table: "stock_serials");

            migrationBuilder.DropColumn(
                name: "bin_id",
                schema: "inventory",
                table: "stock_entries");
        }
    }
}
