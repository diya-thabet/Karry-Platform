using System;
using Karry.BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Maintenance.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Installations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "installations",
                schema: "maintenance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    asset_id = table.Column<Guid>(type: "uuid", nullable: false),
                    position_key = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    part = table.Column<string>(type: "jsonb", nullable: false),
                    cost = table.Column<string>(type: "jsonb", nullable: true),
                    removal = table.Column<string>(type: "jsonb", nullable: true),
                    removed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_installations", x => x.id);
                    table.CheckConstraint("ck_installations_removed", "(removal IS NULL) = (removed_at IS NULL)");
                });

            migrationBuilder.CreateIndex(
                name: "ix_installations_tenant_id",
                schema: "maintenance",
                table: "installations",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_installations_tenant_id_asset_id_position_key",
                schema: "maintenance",
                table: "installations",
                columns: new[] { "tenant_id", "asset_id", "position_key" },
                unique: true,
                filter: "removed_at IS NULL");

            migrationBuilder.EnableTenantRls("maintenance", "installations");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "installations",
                schema: "maintenance");
        }
    }
}
