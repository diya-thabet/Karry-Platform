using System;
using Karry.BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Fuel.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Dips : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "dips",
                schema: "fuel",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    storage_id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    dip_mm = table.Column<int>(type: "integer", nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    photo = table.Column<string>(type: "character varying(71)", maxLength: 71, nullable: false),
                    litres = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: true),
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
                    table.PrimaryKey("pk_dips", x => x.id);
                    table.CheckConstraint("ck_dips_values", "dip_mm >= 0");
                    table.ForeignKey(
                        name: "fk_dips_storages_storage_id",
                        column: x => x.storage_id,
                        principalSchema: "fuel",
                        principalTable: "storages",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_dips_storage_id",
                schema: "fuel",
                table: "dips",
                column: "storage_id");

            migrationBuilder.CreateIndex(
                name: "ix_dips_tenant_id",
                schema: "fuel",
                table: "dips",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_dips_tenant_id_storage_id_at",
                schema: "fuel",
                table: "dips",
                columns: new[] { "tenant_id", "storage_id", "at" });

            // Hand-written (reviewed): tenant data; a signed dip is evidence, so it is append-only (ADR-0046).
            migrationBuilder.EnableTenantRls("fuel", "dips");
            migrationBuilder.Sql("""
                CREATE TRIGGER dips_no_update_delete BEFORE UPDATE OR DELETE ON fuel.dips
                  FOR EACH ROW EXECUTE FUNCTION fuel.reject_history_change();
                CREATE TRIGGER dips_no_truncate BEFORE TRUNCATE ON fuel.dips
                  FOR EACH STATEMENT EXECUTE FUNCTION fuel.reject_history_change();
                REVOKE UPDATE, DELETE, TRUNCATE ON fuel.dips FROM karry_app;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "dips",
                schema: "fuel");
        }
    }
}
