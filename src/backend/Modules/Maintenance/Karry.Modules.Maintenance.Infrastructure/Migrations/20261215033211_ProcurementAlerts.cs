using System;
using Karry.BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Maintenance.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ProcurementAlerts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "procurement_alerts",
                schema: "maintenance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    installation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    figures = table.Column<string>(type: "jsonb", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    order_reference = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    dismiss_reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    in_stock = table.Column<bool>(type: "boolean", nullable: false),
                    raised_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_procurement_alerts", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "settings",
                schema: "maintenance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    buffer_days = table.Column<int>(type: "integer", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_settings", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_procurement_alerts_tenant_id",
                schema: "maintenance",
                table: "procurement_alerts",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_procurement_alerts_tenant_id_installation_id",
                schema: "maintenance",
                table: "procurement_alerts",
                columns: new[] { "tenant_id", "installation_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_settings_tenant_id",
                schema: "maintenance",
                table: "settings",
                column: "tenant_id");

            migrationBuilder.EnableTenantRls("maintenance", "procurement_alerts");
            migrationBuilder.EnableTenantRls("maintenance", "settings");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "procurement_alerts",
                schema: "maintenance");

            migrationBuilder.DropTable(
                name: "settings",
                schema: "maintenance");
        }
    }
}
