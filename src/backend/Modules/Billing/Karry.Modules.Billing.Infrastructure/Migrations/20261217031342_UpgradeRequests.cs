using System;
using Karry.BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Billing.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class UpgradeRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "upgrade_requests",
                schema: "billing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    feature = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    requested_by = table.Column<string>(type: "text", nullable: true),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_upgrade_requests", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_upgrade_requests_tenant_id",
                schema: "billing",
                table: "upgrade_requests",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_upgrade_requests_tenant_id_feature",
                schema: "billing",
                table: "upgrade_requests",
                columns: new[] { "tenant_id", "feature" },
                unique: true,
                filter: "closed_at IS NULL");

            migrationBuilder.EnableTenantRls("billing", "upgrade_requests");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "upgrade_requests",
                schema: "billing");
        }
    }
}
