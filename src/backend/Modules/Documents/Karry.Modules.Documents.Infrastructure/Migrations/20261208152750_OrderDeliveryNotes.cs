using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Documents.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class OrderDeliveryNotes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_envelopes_subject",
                schema: "documents",
                table: "envelopes");

            migrationBuilder.AddCheckConstraint(
                name: "ck_envelopes_subject",
                schema: "documents",
                table: "envelopes",
                sql: "(type = 'shift_report' AND shift_code IS NOT NULL) OR (type IN ('scale_ticket', 'delivery_note', 'daily_close', 'order_delivery_note') AND subject_id IS NOT NULL AND reference IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_envelopes_subject",
                schema: "documents",
                table: "envelopes");

            migrationBuilder.AddCheckConstraint(
                name: "ck_envelopes_subject",
                schema: "documents",
                table: "envelopes",
                sql: "(type = 'shift_report' AND shift_code IS NOT NULL) OR (type IN ('scale_ticket', 'delivery_note', 'daily_close') AND subject_id IS NOT NULL AND reference IS NOT NULL)");
        }
    }
}
