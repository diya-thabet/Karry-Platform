using System;
using Karry.BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Fuel.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Deliveries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "deliveries",
                schema: "fuel",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    storage_id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    supplier = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    note_number = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    ordered_litres = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    delivered_litres = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    dip_before_mm = table.Column<int>(type: "integer", nullable: false),
                    dip_after_mm = table.Column<int>(type: "integer", nullable: false),
                    temperature_c = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: true),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    note_photo = table.Column<string>(type: "character varying(71)", maxLength: 71, nullable: false),
                    meter_photo = table.Column<string>(type: "character varying(71)", maxLength: 71, nullable: true),
                    litres_before = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: true),
                    litres_after = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: true),
                    measured_litres = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: true),
                    calibration_number = table.Column<int>(type: "integer", nullable: true),
                    flags = table.Column<string>(type: "jsonb", nullable: false),
                    signer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    envelope_id = table.Column<Guid>(type: "uuid", nullable: false),
                    command_id = table.Column<Guid>(type: "uuid", nullable: false),
                    record_hash = table.Column<string>(type: "character varying(71)", maxLength: 71, nullable: false),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_deliveries", x => x.id);
                    table.CheckConstraint("ck_deliveries_values", "dip_before_mm >= 0 AND dip_after_mm >= 0 AND delivered_litres >= 0 AND ordered_litres >= 0");
                    table.ForeignKey(
                        name: "fk_deliveries_storages_storage_id",
                        column: x => x.storage_id,
                        principalSchema: "fuel",
                        principalTable: "storages",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_deliveries_storage_id",
                schema: "fuel",
                table: "deliveries",
                column: "storage_id");

            migrationBuilder.CreateIndex(
                name: "ix_deliveries_tenant_id",
                schema: "fuel",
                table: "deliveries",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_deliveries_tenant_id_storage_id_at",
                schema: "fuel",
                table: "deliveries",
                columns: new[] { "tenant_id", "storage_id", "at" });

            // Hand-written (reviewed): tenant data; a signed delivery is evidence, so it is append-only (ADR-0046).
            migrationBuilder.EnableTenantRls("fuel", "deliveries");
            migrationBuilder.Sql("""
                CREATE TRIGGER deliveries_no_update_delete BEFORE UPDATE OR DELETE ON fuel.deliveries
                  FOR EACH ROW EXECUTE FUNCTION fuel.reject_history_change();
                CREATE TRIGGER deliveries_no_truncate BEFORE TRUNCATE ON fuel.deliveries
                  FOR EACH STATEMENT EXECUTE FUNCTION fuel.reject_history_change();
                REVOKE UPDATE, DELETE, TRUNCATE ON fuel.deliveries FROM karry_app;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "deliveries",
                schema: "fuel");
        }
    }
}
