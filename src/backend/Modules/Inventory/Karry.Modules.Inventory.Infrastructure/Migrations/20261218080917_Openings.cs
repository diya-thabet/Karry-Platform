using System;
using Karry.BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Inventory.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Openings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "opening_id",
                schema: "inventory",
                table: "goods_receipts",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "opening_balances",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    lines = table.Column<string>(type: "jsonb", nullable: false),
                    status = table.Column<int>(type: "integer", nullable: false),
                    submitted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    submitted_by = table.Column<string>(type: "text", nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    decided_by = table.Column<string>(type: "text", nullable: true),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    receipt_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_opening_balances", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_opening_balances_tenant_id",
                schema: "inventory",
                table: "opening_balances",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_opening_balances_tenant_id_warehouse_id_status",
                schema: "inventory",
                table: "opening_balances",
                columns: new[] { "tenant_id", "warehouse_id", "status" });

            // Hand-written (reviewed): tenant data.
            migrationBuilder.EnableTenantRls("inventory", "opening_balances");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "opening_balances",
                schema: "inventory");

            migrationBuilder.DropColumn(
                name: "opening_id",
                schema: "inventory",
                table: "goods_receipts");
        }
    }
}
