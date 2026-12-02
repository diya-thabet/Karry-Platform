using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Weighbridge.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class TicketOrigins : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "command_id",
                schema: "weighbridge",
                table: "scale_tickets",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "envelope_id",
                schema: "weighbridge",
                table: "scale_tickets",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.CreateIndex(
                name: "ix_scale_tickets_tenant_id_envelope_id",
                schema: "weighbridge",
                table: "scale_tickets",
                columns: new[] { "tenant_id", "envelope_id" },
                unique: true);

            // A provisional ticket is numbered on sync in the transaction that stores it (ADR-0043 §2), so a stored
            // ticket never changes at all: no update either (ADR-0044 §3). Tickets before this had no way to exist.
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION weighbridge.tickets_append_only() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  IF TG_OP = 'UPDATE' THEN
                    RAISE EXCEPTION 'a scale ticket never changes: reverse it' USING ERRCODE = 'restrict_violation';
                  END IF;
                  RAISE EXCEPTION 'a scale ticket is never deleted: reverse it' USING ERRCODE = 'restrict_violation';
                END $$;
                REVOKE UPDATE ON weighbridge.scale_tickets FROM karry_app;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                GRANT UPDATE ON weighbridge.scale_tickets TO karry_app;
                CREATE OR REPLACE FUNCTION weighbridge.tickets_append_only() RETURNS trigger LANGUAGE plpgsql AS $$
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
                """);

            migrationBuilder.DropIndex(
                name: "ix_scale_tickets_tenant_id_envelope_id",
                schema: "weighbridge",
                table: "scale_tickets");

            migrationBuilder.DropColumn(
                name: "command_id",
                schema: "weighbridge",
                table: "scale_tickets");

            migrationBuilder.DropColumn(
                name: "envelope_id",
                schema: "weighbridge",
                table: "scale_tickets");
        }
    }
}
