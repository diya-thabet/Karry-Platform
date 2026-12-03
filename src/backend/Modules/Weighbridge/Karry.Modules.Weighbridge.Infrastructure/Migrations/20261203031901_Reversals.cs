using System;
using Karry.BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Weighbridge.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Reversals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ticket_reversals",
                schema: "weighbridge",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    ticket_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    weighmaster = table.Column<Guid>(type: "uuid", nullable: false),
                    envelope_id = table.Column<Guid>(type: "uuid", nullable: false),
                    command_id = table.Column<Guid>(type: "uuid", nullable: false),
                    record_hash = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    status = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    decided_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    decline_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ticket_reversals", x => x.id);
                    table.CheckConstraint("ck_ticket_reversals_decided", "(status = 'Pending') = (decided_at IS NULL)");
                });

            migrationBuilder.CreateIndex(
                name: "ix_ticket_reversals_tenant_id",
                schema: "weighbridge",
                table: "ticket_reversals",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_ticket_reversals_tenant_id_envelope_id",
                schema: "weighbridge",
                table: "ticket_reversals",
                columns: new[] { "tenant_id", "envelope_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_ticket_reversals_tenant_id_site_id_requested_at",
                schema: "weighbridge",
                table: "ticket_reversals",
                columns: new[] { "tenant_id", "site_id", "requested_at" });

            migrationBuilder.CreateIndex(
                name: "ix_ticket_reversals_tenant_id_ticket_id",
                schema: "weighbridge",
                table: "ticket_reversals",
                columns: new[] { "tenant_id", "ticket_id" },
                unique: true,
                filter: "status <> 'Declined'");

            // Hand-written (reviewed): reversals are tenant data (RLS) and name a stored ticket. What the desk signed never
            // changes; the one change ever made is the controller's decision, once, from pending (ADR-0051 §2).
            migrationBuilder.EnableTenantRls("weighbridge", "ticket_reversals");
            migrationBuilder.Sql("""
                ALTER TABLE weighbridge.ticket_reversals ADD CONSTRAINT fk_ticket_reversals_scale_tickets
                  FOREIGN KEY (ticket_id) REFERENCES weighbridge.scale_tickets (id);
                CREATE FUNCTION weighbridge.reversals_decided_once() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  IF TG_OP <> 'UPDATE' THEN
                    RAISE EXCEPTION 'a ticket reversal is never deleted' USING ERRCODE = 'restrict_violation';
                  END IF;
                  IF OLD.status <> 'Pending' THEN
                    RAISE EXCEPTION 'a ticket reversal is decided once' USING ERRCODE = 'restrict_violation';
                  END IF;
                  IF to_jsonb(NEW) - 'status' - 'decided_by' - 'decided_at' - 'decline_reason'
                     <> to_jsonb(OLD) - 'status' - 'decided_by' - 'decided_at' - 'decline_reason' THEN
                    RAISE EXCEPTION 'only the decision is added to a signed reversal' USING ERRCODE = 'restrict_violation';
                  END IF;
                  RETURN NEW;
                END $$;
                CREATE TRIGGER ticket_reversals_decided_once BEFORE UPDATE OR DELETE ON weighbridge.ticket_reversals
                  FOR EACH ROW EXECUTE FUNCTION weighbridge.reversals_decided_once();
                CREATE TRIGGER ticket_reversals_no_truncate BEFORE TRUNCATE ON weighbridge.ticket_reversals
                  FOR EACH STATEMENT EXECUTE FUNCTION weighbridge.reversals_decided_once();
                REVOKE DELETE, TRUNCATE ON weighbridge.ticket_reversals FROM karry_app;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ticket_reversals",
                schema: "weighbridge");

            migrationBuilder.Sql("DROP FUNCTION weighbridge.reversals_decided_once();");
        }
    }
}
