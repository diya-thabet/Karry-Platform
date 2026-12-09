using System;
using Karry.BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Fuel.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Dispenses : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "dispenses",
                schema: "fuel",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    storage_id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    asset_id = table.Column<Guid>(type: "uuid", nullable: false),
                    litres = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    totalizer_before = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    totalizer_after = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    meter_id = table.Column<Guid>(type: "uuid", nullable: true),
                    meter_reading = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: true),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    totalizer_before_photo = table.Column<string>(type: "character varying(71)", maxLength: 71, nullable: false),
                    totalizer_after_photo = table.Column<string>(type: "character varying(71)", maxLength: 71, nullable: false),
                    meter_photo = table.Column<string>(type: "character varying(71)", maxLength: 71, nullable: true),
                    flags = table.Column<string>(type: "jsonb", nullable: false),
                    signer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    receiver_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    envelope_id = table.Column<Guid>(type: "uuid", nullable: false),
                    receiver_envelope_id = table.Column<Guid>(type: "uuid", nullable: false),
                    command_id = table.Column<Guid>(type: "uuid", nullable: false),
                    record_hash = table.Column<string>(type: "character varying(71)", maxLength: 71, nullable: false),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_dispenses", x => x.id);
                    table.CheckConstraint("ck_dispenses_values", "litres > 0 AND totalizer_before >= 0 AND totalizer_after >= 0");
                    table.ForeignKey(
                        name: "fk_dispenses_storages_storage_id",
                        column: x => x.storage_id,
                        principalSchema: "fuel",
                        principalTable: "storages",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_dispenses_storage_id",
                schema: "fuel",
                table: "dispenses",
                column: "storage_id");

            migrationBuilder.CreateIndex(
                name: "ix_dispenses_tenant_id",
                schema: "fuel",
                table: "dispenses",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_dispenses_tenant_id_asset_id_at",
                schema: "fuel",
                table: "dispenses",
                columns: new[] { "tenant_id", "asset_id", "at" });

            migrationBuilder.CreateIndex(
                name: "ix_dispenses_tenant_id_storage_id_at",
                schema: "fuel",
                table: "dispenses",
                columns: new[] { "tenant_id", "storage_id", "at" });

            // Hand-written (reviewed): tenant data; a signed refuel is evidence, so it is append-only (ADR-0046).
            migrationBuilder.EnableTenantRls("fuel", "dispenses");
            migrationBuilder.Sql("""
                CREATE TRIGGER dispenses_no_update_delete BEFORE UPDATE OR DELETE ON fuel.dispenses
                  FOR EACH ROW EXECUTE FUNCTION fuel.reject_history_change();
                CREATE TRIGGER dispenses_no_truncate BEFORE TRUNCATE ON fuel.dispenses
                  FOR EACH STATEMENT EXECUTE FUNCTION fuel.reject_history_change();
                REVOKE UPDATE, DELETE, TRUNCATE ON fuel.dispenses FROM karry_app;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "dispenses",
                schema: "fuel");
        }
    }
}
