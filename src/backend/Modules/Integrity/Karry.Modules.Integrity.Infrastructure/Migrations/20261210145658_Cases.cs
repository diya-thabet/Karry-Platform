using System;
using Karry.BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Integrity.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Cases : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "case_id",
                schema: "integrity",
                table: "flags",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "case_comments",
                schema: "integrity",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    case_id = table.Column<Guid>(type: "uuid", nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    text = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_case_comments", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "cases",
                schema: "integrity",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: true),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    assignee = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    opened_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    opened_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    resolved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    resolved_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    resolution = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    resolution_comment = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cases", x => x.id);
                    table.CheckConstraint("ck_cases_resolved", "(resolved_at IS NULL) = (resolution IS NULL) AND (resolved_at IS NULL) = (resolution_comment IS NULL)");
                });

            migrationBuilder.CreateIndex(
                name: "ix_flags_tenant_id_case_id",
                schema: "integrity",
                table: "flags",
                columns: new[] { "tenant_id", "case_id" },
                filter: "case_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_case_comments_tenant_id",
                schema: "integrity",
                table: "case_comments",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_case_comments_tenant_id_case_id_at",
                schema: "integrity",
                table: "case_comments",
                columns: new[] { "tenant_id", "case_id", "at" });

            migrationBuilder.CreateIndex(
                name: "ix_cases_tenant_id",
                schema: "integrity",
                table: "cases",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_cases_tenant_id_site_id_opened_at",
                schema: "integrity",
                table: "cases",
                columns: new[] { "tenant_id", "site_id", "opened_at" });

            migrationBuilder.EnableTenantRls("integrity", "cases");
            migrationBuilder.EnableTenantRls("integrity", "case_comments");

            // An open flag may also be put into a case, once (ADR-0048). What is written on a case is only added.
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION integrity.only_close() RETURNS trigger LANGUAGE plpgsql AS $$
                DECLARE
                  mutable text[] := ARRAY['closed_at', 'close_reason', 'closed_by', 'settlement_reason', 'settlement_comment',
                                          'settlement_proposed_by', 'settlement_proposed_at', 'fraud_suspected_at', 'case_id'];
                BEGIN
                  IF TG_OP = 'UPDATE' AND OLD.closed_at IS NULL
                     AND (OLD.fraud_suspected_at IS NULL OR NEW.fraud_suspected_at IS NOT DISTINCT FROM OLD.fraud_suspected_at)
                     AND (OLD.case_id IS NULL OR NEW.case_id IS NOT DISTINCT FROM OLD.case_id)
                     AND (to_jsonb(NEW) - mutable) = (to_jsonb(OLD) - mutable) THEN
                    RETURN NEW;
                  END IF;
                  RAISE EXCEPTION 'integrity.flags: a flag only closes (% refused)', TG_OP USING ERRCODE = '42501';
                END
                $$;
                """);
            migrationBuilder.Sql("""
                CREATE FUNCTION integrity.only_add() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  RAISE EXCEPTION 'integrity.case_comments is append-only (% refused)', TG_OP USING ERRCODE = '42501';
                END
                $$;
                CREATE TRIGGER case_comments_only_add BEFORE UPDATE OR DELETE ON integrity.case_comments
                  FOR EACH ROW EXECUTE FUNCTION integrity.only_add();
                CREATE TRIGGER case_comments_no_truncate BEFORE TRUNCATE ON integrity.case_comments
                  FOR EACH STATEMENT EXECUTE FUNCTION integrity.only_add();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION integrity.only_close() RETURNS trigger LANGUAGE plpgsql AS $$
                DECLARE
                  mutable text[] := ARRAY['closed_at', 'close_reason', 'closed_by', 'settlement_reason', 'settlement_comment',
                                          'settlement_proposed_by', 'settlement_proposed_at', 'fraud_suspected_at'];
                BEGIN
                  IF TG_OP = 'UPDATE' AND OLD.closed_at IS NULL
                     AND (OLD.fraud_suspected_at IS NULL OR NEW.fraud_suspected_at IS NOT DISTINCT FROM OLD.fraud_suspected_at)
                     AND (to_jsonb(NEW) - mutable) = (to_jsonb(OLD) - mutable) THEN
                    RETURN NEW;
                  END IF;
                  RAISE EXCEPTION 'integrity.flags: a flag only closes (% refused)', TG_OP USING ERRCODE = '42501';
                END
                $$;
                """);
            migrationBuilder.DropTable(
                name: "case_comments",
                schema: "integrity");

            migrationBuilder.DropTable(
                name: "cases",
                schema: "integrity");

            migrationBuilder.DropIndex(
                name: "ix_flags_tenant_id_case_id",
                schema: "integrity",
                table: "flags");

            migrationBuilder.DropColumn(
                name: "case_id",
                schema: "integrity",
                table: "flags");

            migrationBuilder.Sql("DROP FUNCTION integrity.only_add();");
        }
    }
}
