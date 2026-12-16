using System;
using Karry.BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Maintenance.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Downtime : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "downtime_events",
                schema: "maintenance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    asset_id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cause = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    work_order_id = table.Column<Guid>(type: "uuid", nullable: true),
                    placed = table.Column<bool>(type: "boolean", nullable: false),
                    note = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_downtime_events", x => x.id);
                    table.CheckConstraint("ck_downtime_events_times", "ended_at IS NULL OR ended_at > started_at");
                });

            migrationBuilder.CreateIndex(
                name: "ix_downtime_events_tenant_id",
                schema: "maintenance",
                table: "downtime_events",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_downtime_events_tenant_id_asset_id_started_at",
                schema: "maintenance",
                table: "downtime_events",
                columns: new[] { "tenant_id", "asset_id", "started_at" });

            migrationBuilder.CreateIndex(
                name: "ix_downtime_events_tenant_id_work_order_id",
                schema: "maintenance",
                table: "downtime_events",
                columns: new[] { "tenant_id", "work_order_id" },
                unique: true,
                filter: "work_order_id IS NOT NULL");
            migrationBuilder.EnableTenantRls("maintenance", "downtime_events");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "downtime_events",
                schema: "maintenance");
        }
    }
}
