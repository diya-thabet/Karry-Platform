using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Inventory.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class TransferDifferences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "arrival",
                schema: "inventory",
                table: "stock_transfers",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "settlements",
                schema: "inventory",
                table: "stock_transfers",
                type: "jsonb",
                nullable: false,
                defaultValueSql: "'[]'::jsonb");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "arrival",
                schema: "inventory",
                table: "stock_transfers");

            migrationBuilder.DropColumn(
                name: "settlements",
                schema: "inventory",
                table: "stock_transfers");
        }
    }
}
