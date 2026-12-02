using System;
using Karry.BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Weighbridge.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Tickets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "stored_tare_allowed",
                schema: "weighbridge",
                table: "numbering_settings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "scale_tickets",
                schema: "weighbridge",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<long>(type: "bigint", nullable: true),
                    provisional_number = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    weighmaster = table.Column<Guid>(type: "uuid", nullable: false),
                    direction = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    truck_id = table.Column<Guid>(type: "uuid", nullable: false),
                    driver = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: true),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    order_id = table.Column<Guid>(type: "uuid", nullable: true),
                    first_kg = table.Column<decimal>(type: "numeric(9,0)", precision: 9, scale: 0, nullable: false),
                    first_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    first_source = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    first_photo = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    second_kg = table.Column<decimal>(type: "numeric(9,0)", precision: 9, scale: 0, nullable: false),
                    second_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    second_source = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    second_photo = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    net_kg = table.Column<decimal>(type: "numeric(9,0)", precision: 9, scale: 0, nullable: false),
                    tonnes = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: false),
                    cubic_metres_loose = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: true),
                    priced_quantity = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    sale = table.Column<string>(type: "jsonb", nullable: false),
                    flags = table.Column<string>(type: "jsonb", nullable: false),
                    override_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    override_reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    issued_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_scale_tickets", x => x.id);
                    table.CheckConstraint("ck_scale_tickets_net", "net_kg >= 0");
                    table.CheckConstraint("ck_scale_tickets_numbered", "number IS NOT NULL OR provisional_number IS NOT NULL");
                });

            migrationBuilder.CreateIndex(
                name: "ix_scale_tickets_tenant_id",
                schema: "weighbridge",
                table: "scale_tickets",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_scale_tickets_tenant_id_device_id_provisional_number",
                schema: "weighbridge",
                table: "scale_tickets",
                columns: new[] { "tenant_id", "device_id", "provisional_number" },
                unique: true,
                filter: "provisional_number IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_scale_tickets_tenant_id_site_id_issued_at",
                schema: "weighbridge",
                table: "scale_tickets",
                columns: new[] { "tenant_id", "site_id", "issued_at" });

            migrationBuilder.CreateIndex(
                name: "ix_scale_tickets_tenant_id_site_id_number",
                schema: "weighbridge",
                table: "scale_tickets",
                columns: new[] { "tenant_id", "site_id", "number" },
                unique: true,
                filter: "number IS NOT NULL");

            // Hand-written (reviewed): tickets are tenant data and append-only (ADR-0044 §3). The one change ever made is a
            // provisional ticket getting its final number on sync (ADR-0043 §2), everything else as it was signed.
            migrationBuilder.EnableTenantRls("weighbridge", "scale_tickets");
            migrationBuilder.Sql("""
                CREATE FUNCTION weighbridge.tickets_append_only() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  IF TG_OP <> 'UPDATE' THEN
                    RAISE EXCEPTION 'a scale ticket is never deleted: reverse it' USING ERRCODE = 'restrict_violation';
                  END IF;
                  IF OLD.number IS NOT NULL OR NEW.number IS NULL THEN
                    RAISE EXCEPTION 'a scale ticket never changes: reverse it' USING ERRCODE = 'restrict_violation';
                  END IF;
                  IF to_jsonb(NEW) - 'number' <> to_jsonb(OLD) - 'number' THEN
                    RAISE EXCEPTION 'only a provisional ticket''s final number is ever set' USING ERRCODE = 'restrict_violation';
                  END IF;
                  RETURN NEW;
                END $$;
                CREATE TRIGGER scale_tickets_append_only BEFORE UPDATE OR DELETE ON weighbridge.scale_tickets
                  FOR EACH ROW EXECUTE FUNCTION weighbridge.tickets_append_only();
                CREATE TRIGGER scale_tickets_no_truncate BEFORE TRUNCATE ON weighbridge.scale_tickets
                  FOR EACH STATEMENT EXECUTE FUNCTION weighbridge.tickets_append_only();
                REVOKE DELETE, TRUNCATE ON weighbridge.scale_tickets FROM karry_app;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "scale_tickets",
                schema: "weighbridge");

            migrationBuilder.DropColumn(
                name: "stored_tare_allowed",
                schema: "weighbridge",
                table: "numbering_settings");

            migrationBuilder.Sql("DROP FUNCTION weighbridge.tickets_append_only();");
        }
    }
}
