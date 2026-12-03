using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Weighbridge.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CorrectedTickets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "corrects_reversal_id",
                schema: "weighbridge",
                table: "scale_tickets",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "corrects_ticket_id",
                schema: "weighbridge",
                table: "scale_tickets",
                type: "uuid",
                nullable: true);

            // Hand-written (reviewed): a corrected ticket names both the original and the reversal, each stored, and a
            // reversal is corrected by one ticket at most (ADR-0051 §3). The columns go with the table's append-only rule.
            migrationBuilder.Sql("""
                ALTER TABLE weighbridge.scale_tickets ADD CONSTRAINT ck_scale_tickets_corrects
                  CHECK ((corrects_ticket_id IS NULL) = (corrects_reversal_id IS NULL));
                ALTER TABLE weighbridge.scale_tickets ADD CONSTRAINT fk_scale_tickets_corrects_ticket
                  FOREIGN KEY (corrects_ticket_id) REFERENCES weighbridge.scale_tickets (id);
                ALTER TABLE weighbridge.scale_tickets ADD CONSTRAINT fk_scale_tickets_corrects_reversal
                  FOREIGN KEY (corrects_reversal_id) REFERENCES weighbridge.ticket_reversals (id);
                CREATE UNIQUE INDEX ix_scale_tickets_tenant_id_corrects_reversal_id
                  ON weighbridge.scale_tickets (tenant_id, corrects_reversal_id) WHERE corrects_reversal_id IS NOT NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The index, check and keys go with the columns.
            migrationBuilder.DropColumn(
                name: "corrects_reversal_id",
                schema: "weighbridge",
                table: "scale_tickets");

            migrationBuilder.DropColumn(
                name: "corrects_ticket_id",
                schema: "weighbridge",
                table: "scale_tickets");
        }
    }
}
