using System;
using Karry.BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Maintenance.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PreventivePlans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "preventive_plans",
                schema: "maintenance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    asset_type = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    asset_id = table.Column<Guid>(type: "uuid", nullable: true),
                    site_id = table.Column<Guid>(type: "uuid", nullable: true),
                    tasks = table.Column<string>(type: "jsonb", nullable: false),
                    is_archived = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_preventive_plans", x => x.id);
                    table.CheckConstraint("ck_preventive_plans_scope", "(asset_type IS NULL) <> (asset_id IS NULL)");
                });

            migrationBuilder.CreateIndex(
                name: "ix_preventive_plans_tenant_id",
                schema: "maintenance",
                table: "preventive_plans",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_preventive_plans_tenant_id_asset_id",
                schema: "maintenance",
                table: "preventive_plans",
                columns: new[] { "tenant_id", "asset_id" });

            migrationBuilder.CreateIndex(
                name: "ix_preventive_plans_tenant_id_asset_type",
                schema: "maintenance",
                table: "preventive_plans",
                columns: new[] { "tenant_id", "asset_type" });

            migrationBuilder.EnableTenantRls("maintenance", "preventive_plans");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "preventive_plans",
                schema: "maintenance");
        }
    }
}
