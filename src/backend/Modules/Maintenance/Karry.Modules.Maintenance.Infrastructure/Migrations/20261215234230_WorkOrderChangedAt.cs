using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Maintenance.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class WorkOrderChangedAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "changed_at",
                schema: "maintenance",
                table: "work_orders",
                type: "timestamp with time zone",
                nullable: false,
                defaultValueSql: "now()");

            migrationBuilder.CreateIndex(
                name: "ix_work_orders_tenant_id_site_id_changed_at",
                schema: "maintenance",
                table: "work_orders",
                columns: new[] { "tenant_id", "site_id", "changed_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_work_orders_tenant_id_site_id_changed_at",
                schema: "maintenance",
                table: "work_orders");

            migrationBuilder.DropColumn(
                name: "changed_at",
                schema: "maintenance",
                table: "work_orders");
        }
    }
}
