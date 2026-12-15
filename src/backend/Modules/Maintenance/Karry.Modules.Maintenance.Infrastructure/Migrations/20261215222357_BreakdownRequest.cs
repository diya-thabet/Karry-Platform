using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Maintenance.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class BreakdownRequest : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "machine_stopped",
                schema: "maintenance",
                table: "work_orders",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "photos",
                schema: "maintenance",
                table: "work_orders",
                type: "jsonb",
                nullable: false,
                defaultValueSql: "'[]'::jsonb");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "machine_stopped",
                schema: "maintenance",
                table: "work_orders");

            migrationBuilder.DropColumn(
                name: "photos",
                schema: "maintenance",
                table: "work_orders");
        }
    }
}
