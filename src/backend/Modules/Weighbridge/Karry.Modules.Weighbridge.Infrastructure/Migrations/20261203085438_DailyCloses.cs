using System;
using Karry.BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Weighbridge.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class DailyCloses : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "daily_closes",
                schema: "weighbridge",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    day = table.Column<DateOnly>(type: "date", nullable: false),
                    from_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    to_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    totals = table.Column<string>(type: "jsonb", nullable: false),
                    totals_hash = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    weighmaster = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    envelope_id = table.Column<Guid>(type: "uuid", nullable: false),
                    command_id = table.Column<Guid>(type: "uuid", nullable: false),
                    record_hash = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_daily_closes", x => x.id);
                    table.CheckConstraint("ck_daily_closes_day", "from_at < to_at");
                });

            migrationBuilder.CreateIndex(
                name: "ix_daily_closes_tenant_id",
                schema: "weighbridge",
                table: "daily_closes",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_daily_closes_tenant_id_envelope_id",
                schema: "weighbridge",
                table: "daily_closes",
                columns: new[] { "tenant_id", "envelope_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_daily_closes_tenant_id_site_id_day",
                schema: "weighbridge",
                table: "daily_closes",
                columns: new[] { "tenant_id", "site_id", "day" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_daily_closes_tenant_id_site_id_from_at",
                schema: "weighbridge",
                table: "daily_closes",
                columns: new[] { "tenant_id", "site_id", "from_at" });

            // Hand-written (reviewed): closes are tenant data (RLS), and a close never changes nor goes (ADR-0051 §6).
            migrationBuilder.EnableTenantRls("weighbridge", "daily_closes");
            migrationBuilder.Sql("""
                CREATE FUNCTION weighbridge.daily_closes_immutable() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  RAISE EXCEPTION 'a daily close never changes nor goes' USING ERRCODE = 'restrict_violation';
                END $$;
                CREATE TRIGGER daily_closes_immutable BEFORE UPDATE OR DELETE ON weighbridge.daily_closes
                  FOR EACH ROW EXECUTE FUNCTION weighbridge.daily_closes_immutable();
                CREATE TRIGGER daily_closes_no_truncate BEFORE TRUNCATE ON weighbridge.daily_closes
                  FOR EACH STATEMENT EXECUTE FUNCTION weighbridge.daily_closes_immutable();
                REVOKE UPDATE, DELETE, TRUNCATE ON weighbridge.daily_closes FROM karry_app;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "daily_closes",
                schema: "weighbridge");
            migrationBuilder.Sql("DROP FUNCTION weighbridge.daily_closes_immutable();");
        }
    }
}
