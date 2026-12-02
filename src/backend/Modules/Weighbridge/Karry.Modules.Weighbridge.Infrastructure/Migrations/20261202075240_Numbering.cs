using System;
using Karry.BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Weighbridge.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Numbering : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "number_blocks",
                schema: "weighbridge",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    first = table.Column<long>(type: "bigint", nullable: false),
                    last = table.Column<long>(type: "bigint", nullable: false),
                    next = table.Column<long>(type: "bigint", nullable: false),
                    status = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    reserved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_number_blocks", x => x.id);
                    table.CheckConstraint("ck_number_blocks_closed", "(status = 'Open') = (closed_at IS NULL)");
                    table.CheckConstraint("ck_number_blocks_range", "first >= 1 AND last >= first AND next >= first AND next <= last + 1");
                });

            migrationBuilder.CreateTable(
                name: "numbering_settings",
                schema: "weighbridge",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    policy = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_numbering_settings", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "site_ticket_counters",
                schema: "weighbridge",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    next = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_site_ticket_counters", x => new { x.tenant_id, x.site_id });
                    table.CheckConstraint("ck_site_ticket_counters_next", "next >= 1");
                });

            migrationBuilder.CreateIndex(
                name: "ix_number_blocks_tenant_id",
                schema: "weighbridge",
                table: "number_blocks",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_number_blocks_tenant_id_device_id_status",
                schema: "weighbridge",
                table: "number_blocks",
                columns: new[] { "tenant_id", "device_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_number_blocks_tenant_id_site_id_first",
                schema: "weighbridge",
                table: "number_blocks",
                columns: new[] { "tenant_id", "site_id", "first" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_numbering_settings_tenant_id",
                schema: "weighbridge",
                table: "numbering_settings",
                column: "tenant_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_site_ticket_counters_tenant_id",
                schema: "weighbridge",
                table: "site_ticket_counters",
                column: "tenant_id");

            // Hand-written (reviewed): numbering is tenant data, and numbers are never released (ADR-0043 §1). A counter
            // only moves forward; a block keeps its site, desk and range, and its next number only moves forward; neither
            // is ever deleted.
            migrationBuilder.EnableTenantRls("weighbridge", "site_ticket_counters");
            migrationBuilder.EnableTenantRls("weighbridge", "number_blocks");
            migrationBuilder.EnableTenantRls("weighbridge", "numbering_settings");
            migrationBuilder.Sql("""
                CREATE FUNCTION weighbridge.numbers_only_move_forward() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  IF TG_OP <> 'UPDATE' THEN
                    RAISE EXCEPTION 'ticket numbers are never released (%)', TG_TABLE_NAME USING ERRCODE = 'restrict_violation';
                  END IF;
                  IF NEW.tenant_id <> OLD.tenant_id OR NEW.site_id <> OLD.site_id OR NEW.next < OLD.next THEN
                    RAISE EXCEPTION 'ticket numbers only move forward (%)', TG_TABLE_NAME USING ERRCODE = 'restrict_violation';
                  END IF;
                  -- Nested: PL/pgSQL resolves NEW.device_id even after a false AND, and counters have no such column.
                  IF TG_TABLE_NAME = 'number_blocks' THEN
                    IF NEW.device_id <> OLD.device_id OR NEW.first <> OLD.first OR NEW.last <> OLD.last THEN
                      RAISE EXCEPTION 'a block keeps its desk and its range' USING ERRCODE = 'restrict_violation';
                    END IF;
                  END IF;
                  RETURN NEW;
                END $$;
                CREATE TRIGGER site_ticket_counters_forward BEFORE UPDATE OR DELETE ON weighbridge.site_ticket_counters
                  FOR EACH ROW EXECUTE FUNCTION weighbridge.numbers_only_move_forward();
                CREATE TRIGGER number_blocks_forward BEFORE UPDATE OR DELETE ON weighbridge.number_blocks
                  FOR EACH ROW EXECUTE FUNCTION weighbridge.numbers_only_move_forward();
                REVOKE DELETE, TRUNCATE ON weighbridge.site_ticket_counters, weighbridge.number_blocks FROM karry_app;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "number_blocks",
                schema: "weighbridge");

            migrationBuilder.DropTable(
                name: "numbering_settings",
                schema: "weighbridge");

            migrationBuilder.DropTable(
                name: "site_ticket_counters",
                schema: "weighbridge");

            migrationBuilder.Sql("DROP FUNCTION weighbridge.numbers_only_move_forward();");
        }
    }
}
