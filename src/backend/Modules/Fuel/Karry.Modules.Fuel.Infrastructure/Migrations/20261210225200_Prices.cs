using System;
using Karry.BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Fuel.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Prices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "prices",
                schema: "fuel",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    month = table.Column<DateOnly>(type: "date", nullable: false),
                    price_per_litre = table.Column<decimal>(type: "numeric(14,4)", precision: 14, scale: 4, nullable: false),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    set_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    set_by = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_prices", x => x.id);
                    table.CheckConstraint("ck_prices_values", "price_per_litre > 0");
                });

            migrationBuilder.CreateIndex(
                name: "ix_prices_tenant_id",
                schema: "fuel",
                table: "prices",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_prices_tenant_id_month",
                schema: "fuel",
                table: "prices",
                columns: new[] { "tenant_id", "month" });

            // Hand-written (reviewed): tenant data; what a report was valued at is evidence, so it is append-only (ADR-0053).
            migrationBuilder.EnableTenantRls("fuel", "prices");
            migrationBuilder.Sql("""
                CREATE TRIGGER prices_no_update_delete BEFORE UPDATE OR DELETE ON fuel.prices
                  FOR EACH ROW EXECUTE FUNCTION fuel.reject_history_change();
                CREATE TRIGGER prices_no_truncate BEFORE TRUNCATE ON fuel.prices
                  FOR EACH STATEMENT EXECUTE FUNCTION fuel.reject_history_change();
                REVOKE UPDATE, DELETE, TRUNCATE ON fuel.prices FROM karry_app;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "prices",
                schema: "fuel");
        }
    }
}
