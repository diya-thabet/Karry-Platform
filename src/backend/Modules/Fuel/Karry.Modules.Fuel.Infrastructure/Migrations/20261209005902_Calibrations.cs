using System;
using Karry.BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Fuel.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Calibrations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "calibrations",
                schema: "fuel",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    storage_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<int>(type: "integer", nullable: false),
                    effective_from = table.Column<DateOnly>(type: "date", nullable: false),
                    points = table.Column<string>(type: "jsonb", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_calibrations", x => x.id);
                    table.CheckConstraint("ck_calibrations_number", "number > 0");
                    table.ForeignKey(
                        name: "fk_calibrations_storages_storage_id",
                        column: x => x.storage_id,
                        principalSchema: "fuel",
                        principalTable: "storages",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_calibrations_storage_id",
                schema: "fuel",
                table: "calibrations",
                column: "storage_id");

            migrationBuilder.CreateIndex(
                name: "ix_calibrations_tenant_id",
                schema: "fuel",
                table: "calibrations",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_calibrations_tenant_id_storage_id_number",
                schema: "fuel",
                table: "calibrations",
                columns: new[] { "tenant_id", "storage_id", "number" },
                unique: true);

            // Hand-written (reviewed): tenant data; a table in use is evidence, so versions are append-only (ADR-0046).
            migrationBuilder.EnableTenantRls("fuel", "calibrations");
            migrationBuilder.Sql("""
                CREATE FUNCTION fuel.reject_history_change() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  RAISE EXCEPTION '%.% is append-only (% refused)', TG_TABLE_SCHEMA, TG_TABLE_NAME, TG_OP USING ERRCODE = '42501';
                END
                $$;
                CREATE TRIGGER calibrations_no_update_delete BEFORE UPDATE OR DELETE ON fuel.calibrations
                  FOR EACH ROW EXECUTE FUNCTION fuel.reject_history_change();
                CREATE TRIGGER calibrations_no_truncate BEFORE TRUNCATE ON fuel.calibrations
                  FOR EACH STATEMENT EXECUTE FUNCTION fuel.reject_history_change();
                REVOKE UPDATE, DELETE, TRUNCATE ON fuel.calibrations FROM karry_app;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "calibrations",
                schema: "fuel");

            migrationBuilder.Sql("DROP FUNCTION fuel.reject_history_change();");
        }
    }
}
