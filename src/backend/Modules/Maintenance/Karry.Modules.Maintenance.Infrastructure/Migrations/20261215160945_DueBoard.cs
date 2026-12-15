using System;
using Karry.BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Maintenance.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class DueBoard : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "cancelled_at",
                schema: "maintenance",
                table: "work_orders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "completed_at",
                schema: "maintenance",
                table: "work_orders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "plan_task_id",
                schema: "maintenance",
                table: "work_orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "due_soon_days",
                schema: "maintenance",
                table: "settings",
                type: "integer",
                nullable: false,
                defaultValue: 7);

            migrationBuilder.AddColumn<int>(
                name: "due_soon_share_percent",
                schema: "maintenance",
                table: "settings",
                type: "integer",
                nullable: false,
                defaultValue: 10);

            migrationBuilder.CreateTable(
                name: "plan_baselines",
                schema: "maintenance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    plan_task_id = table.Column<Guid>(type: "uuid", nullable: false),
                    asset_id = table.Column<Guid>(type: "uuid", nullable: false),
                    since = table.Column<DateOnly>(type: "date", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_plan_baselines", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_work_orders_tenant_id_plan_task_id_asset_id",
                schema: "maintenance",
                table: "work_orders",
                columns: new[] { "tenant_id", "plan_task_id", "asset_id" },
                unique: true,
                filter: "plan_task_id IS NOT NULL AND status NOT IN ('Verified', 'Closed', 'Cancelled')");

            migrationBuilder.CreateIndex(
                name: "ix_plan_baselines_tenant_id",
                schema: "maintenance",
                table: "plan_baselines",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_plan_baselines_tenant_id_plan_task_id_asset_id",
                schema: "maintenance",
                table: "plan_baselines",
                columns: new[] { "tenant_id", "plan_task_id", "asset_id" },
                unique: true);

            migrationBuilder.EnableTenantRls("maintenance", "plan_baselines");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "plan_baselines",
                schema: "maintenance");

            migrationBuilder.DropIndex(
                name: "ix_work_orders_tenant_id_plan_task_id_asset_id",
                schema: "maintenance",
                table: "work_orders");

            migrationBuilder.DropColumn(
                name: "cancelled_at",
                schema: "maintenance",
                table: "work_orders");

            migrationBuilder.DropColumn(
                name: "completed_at",
                schema: "maintenance",
                table: "work_orders");

            migrationBuilder.DropColumn(
                name: "plan_task_id",
                schema: "maintenance",
                table: "work_orders");

            migrationBuilder.DropColumn(
                name: "due_soon_days",
                schema: "maintenance",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "due_soon_share_percent",
                schema: "maintenance",
                table: "settings");
        }
    }
}
