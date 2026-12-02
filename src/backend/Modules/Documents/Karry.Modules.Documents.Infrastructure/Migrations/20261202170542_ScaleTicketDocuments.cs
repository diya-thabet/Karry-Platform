using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Documents.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ScaleTicketDocuments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "shift_code",
                schema: "documents",
                table: "envelopes",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(20)",
                oldMaxLength: 20);

            migrationBuilder.AddColumn<string>(
                name: "reference",
                schema: "documents",
                table: "envelopes",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "subject_id",
                schema: "documents",
                table: "envelopes",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_envelopes_tenant_id_subject_id",
                schema: "documents",
                table: "envelopes",
                columns: new[] { "tenant_id", "subject_id" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_envelopes_subject",
                schema: "documents",
                table: "envelopes",
                sql: "(type = 'shift_report' AND shift_code IS NOT NULL) OR (type = 'scale_ticket' AND subject_id IS NOT NULL AND reference IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_envelopes_tenant_id_subject_id",
                schema: "documents",
                table: "envelopes");

            migrationBuilder.DropCheckConstraint(
                name: "ck_envelopes_subject",
                schema: "documents",
                table: "envelopes");

            migrationBuilder.DropColumn(
                name: "reference",
                schema: "documents",
                table: "envelopes");

            migrationBuilder.DropColumn(
                name: "subject_id",
                schema: "documents",
                table: "envelopes");

            migrationBuilder.AlterColumn<string>(
                name: "shift_code",
                schema: "documents",
                table: "envelopes",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "character varying(20)",
                oldMaxLength: 20,
                oldNullable: true);
        }
    }
}
