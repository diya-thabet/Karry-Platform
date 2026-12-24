using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Inventory.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class StockEntriesByTime : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_stock_entries_tenant_id_warehouse_id_posted_at",
                schema: "inventory",
                table: "stock_entries",
                columns: new[] { "tenant_id", "warehouse_id", "posted_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_stock_entries_tenant_id_warehouse_id_posted_at",
                schema: "inventory",
                table: "stock_entries");
        }
    }
}
