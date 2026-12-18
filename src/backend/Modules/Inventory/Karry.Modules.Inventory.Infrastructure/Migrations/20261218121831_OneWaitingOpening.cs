using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Inventory.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class OneWaitingOpening : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_opening_balances_tenant_id_warehouse_id",
                schema: "inventory",
                table: "opening_balances",
                columns: new[] { "tenant_id", "warehouse_id" },
                unique: true,
                filter: "status = 1");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_opening_balances_tenant_id_warehouse_id",
                schema: "inventory",
                table: "opening_balances");
        }
    }
}
