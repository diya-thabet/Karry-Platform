using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Maintenance.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class WorkOrderCosts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "costs",
                schema: "maintenance",
                table: "work_orders",
                type: "jsonb",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "costs",
                schema: "maintenance",
                table: "work_orders");
        }
    }
}
