using System;
using Karry.BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Inventory.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Keepers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "warehouse_keepers",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    from_day = table.Column<DateOnly>(type: "date", nullable: false),
                    to_day = table.Column<DateOnly>(type: "date", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_warehouse_keepers", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_warehouse_keepers_tenant_id",
                schema: "inventory",
                table: "warehouse_keepers",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_warehouse_keepers_tenant_id_user_id",
                schema: "inventory",
                table: "warehouse_keepers",
                columns: new[] { "tenant_id", "user_id" });

            migrationBuilder.CreateIndex(
                name: "ix_warehouse_keepers_tenant_id_warehouse_id",
                schema: "inventory",
                table: "warehouse_keepers",
                columns: new[] { "tenant_id", "warehouse_id" });

            migrationBuilder.EnableTenantRls("inventory", "warehouse_keepers");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "warehouse_keepers",
                schema: "inventory");
        }
    }
}
