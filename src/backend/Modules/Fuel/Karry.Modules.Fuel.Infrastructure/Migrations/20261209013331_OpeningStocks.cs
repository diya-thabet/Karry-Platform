using System;
using Karry.BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Fuel.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class OpeningStocks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "opening_stocks",
                schema: "fuel",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    storage_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<int>(type: "integer", nullable: false),
                    measured_on = table.Column<DateOnly>(type: "date", nullable: false),
                    dip_cm = table.Column<decimal>(type: "numeric(6,1)", precision: 6, scale: 1, nullable: false),
                    litres = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    calibration_number = table.Column<int>(type: "integer", nullable: false),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    recorded_by = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_opening_stocks", x => x.id);
                    table.CheckConstraint("ck_opening_stocks_values", "number > 0 AND litres >= 0");
                    table.ForeignKey(
                        name: "fk_opening_stocks_storages_storage_id",
                        column: x => x.storage_id,
                        principalSchema: "fuel",
                        principalTable: "storages",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_opening_stocks_storage_id",
                schema: "fuel",
                table: "opening_stocks",
                column: "storage_id");

            migrationBuilder.CreateIndex(
                name: "ix_opening_stocks_tenant_id",
                schema: "fuel",
                table: "opening_stocks",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_opening_stocks_tenant_id_storage_id_number",
                schema: "fuel",
                table: "opening_stocks",
                columns: new[] { "tenant_id", "storage_id", "number" },
                unique: true);

            // Hand-written (reviewed): tenant data; a declared stock is evidence, so it is append-only (ADR-0046).
            migrationBuilder.EnableTenantRls("fuel", "opening_stocks");
            migrationBuilder.Sql("""
                CREATE TRIGGER opening_stocks_no_update_delete BEFORE UPDATE OR DELETE ON fuel.opening_stocks
                  FOR EACH ROW EXECUTE FUNCTION fuel.reject_history_change();
                CREATE TRIGGER opening_stocks_no_truncate BEFORE TRUNCATE ON fuel.opening_stocks
                  FOR EACH STATEMENT EXECUTE FUNCTION fuel.reject_history_change();
                REVOKE UPDATE, DELETE, TRUNCATE ON fuel.opening_stocks FROM karry_app;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "opening_stocks",
                schema: "fuel");
        }
    }
}
