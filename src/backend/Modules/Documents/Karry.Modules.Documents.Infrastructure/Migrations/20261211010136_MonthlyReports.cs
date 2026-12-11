using System;
using Karry.BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Documents.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class MonthlyReports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_envelopes_subject",
                schema: "documents",
                table: "envelopes");

            migrationBuilder.AlterColumn<Guid>(
                name: "site_id",
                schema: "documents",
                table: "envelopes",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.CreateTable(
                name: "monthly_reports",
                schema: "documents",
                columns: table => new
                {
                    envelope_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    month = table.Column<DateOnly>(type: "date", nullable: false),
                    pdf = table.Column<byte[]>(type: "bytea", nullable: false),
                    made_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_monthly_reports", x => x.envelope_id);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_envelopes_subject",
                schema: "documents",
                table: "envelopes",
                sql: "(type = 'shift_report' AND shift_code IS NOT NULL) OR (type IN ('scale_ticket', 'delivery_note', 'daily_close', 'order_delivery_note') AND subject_id IS NOT NULL AND reference IS NOT NULL) OR (type = 'monthly_report' AND site_id IS NULL AND reference IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "ix_monthly_reports_tenant_id",
                schema: "documents",
                table: "monthly_reports",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_monthly_reports_tenant_id_month",
                schema: "documents",
                table: "monthly_reports",
                columns: new[] { "tenant_id", "month" },
                unique: true);

            // Hand-written (reviewed): tenant data; a report as made is what was signed, so the app cannot change it (ADR-0053).
            migrationBuilder.EnableTenantRls("documents", "monthly_reports");
            migrationBuilder.Sql("REVOKE UPDATE, DELETE, TRUNCATE ON documents.monthly_reports FROM karry_app;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "monthly_reports",
                schema: "documents");

            migrationBuilder.DropCheckConstraint(
                name: "ck_envelopes_subject",
                schema: "documents",
                table: "envelopes");

            migrationBuilder.AlterColumn<Guid>(
                name: "site_id",
                schema: "documents",
                table: "envelopes",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_envelopes_subject",
                schema: "documents",
                table: "envelopes",
                sql: "(type = 'shift_report' AND shift_code IS NOT NULL) OR (type IN ('scale_ticket', 'delivery_note', 'daily_close', 'order_delivery_note') AND subject_id IS NOT NULL AND reference IS NOT NULL)");
        }
    }
}
