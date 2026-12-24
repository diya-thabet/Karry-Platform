using System;
using Karry.BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Inventory.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class SignedIssues : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "signed_issue_id",
                schema: "inventory",
                table: "stock_issues",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "signed_issues",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    work_order_id = table.Column<Guid>(type: "uuid", nullable: true),
                    asset_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    lines = table.Column<string>(type: "jsonb", nullable: false),
                    signed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    issuer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    receiver_id = table.Column<Guid>(type: "uuid", nullable: false),
                    issuer_envelope_id = table.Column<Guid>(type: "uuid", nullable: false),
                    receiver_envelope_id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    command_id = table.Column<Guid>(type: "uuid", nullable: false),
                    record_hash = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    flags = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_signed_issues", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "unposted_issues",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    status = table.Column<int>(type: "integer", nullable: false),
                    opened_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    settled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    settled_by = table.Column<string>(type: "text", nullable: true),
                    corrections = table.Column<string>(type: "jsonb", nullable: false),
                    closed_for = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_unposted_issues", x => x.id);
                    table.ForeignKey(
                        name: "fk_unposted_issues_signed_issues_id",
                        column: x => x.id,
                        principalSchema: "inventory",
                        principalTable: "signed_issues",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_stock_issues_signed_issue_id",
                schema: "inventory",
                table: "stock_issues",
                column: "signed_issue_id");

            migrationBuilder.CreateIndex(
                name: "ix_stock_issues_tenant_id_signed_issue_id",
                schema: "inventory",
                table: "stock_issues",
                columns: new[] { "tenant_id", "signed_issue_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_signed_issues_tenant_id",
                schema: "inventory",
                table: "signed_issues",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_signed_issues_tenant_id_warehouse_id_signed_at",
                schema: "inventory",
                table: "signed_issues",
                columns: new[] { "tenant_id", "warehouse_id", "signed_at" });

            migrationBuilder.CreateIndex(
                name: "ix_unposted_issues_tenant_id",
                schema: "inventory",
                table: "unposted_issues",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_unposted_issues_tenant_id_warehouse_id_status",
                schema: "inventory",
                table: "unposted_issues",
                columns: new[] { "tenant_id", "warehouse_id", "status" });

            migrationBuilder.AddForeignKey(
                name: "fk_stock_issues_signed_issues_signed_issue_id",
                schema: "inventory",
                table: "stock_issues",
                column: "signed_issue_id",
                principalSchema: "inventory",
                principalTable: "signed_issues",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.EnableTenantRls("inventory", "signed_issues");
            migrationBuilder.EnableTenantRls("inventory", "unposted_issues");
            migrationBuilder.Sql("""
                CREATE TRIGGER signed_issues_no_update_delete BEFORE UPDATE OR DELETE ON inventory.signed_issues
                  FOR EACH ROW EXECUTE FUNCTION inventory.reject_history_change();
                CREATE TRIGGER signed_issues_no_truncate BEFORE TRUNCATE ON inventory.signed_issues
                  FOR EACH STATEMENT EXECUTE FUNCTION inventory.reject_history_change();
                REVOKE UPDATE, DELETE, TRUNCATE ON inventory.signed_issues FROM karry_app;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_stock_issues_signed_issues_signed_issue_id",
                schema: "inventory",
                table: "stock_issues");

            migrationBuilder.DropTable(
                name: "unposted_issues",
                schema: "inventory");

            migrationBuilder.DropTable(
                name: "signed_issues",
                schema: "inventory");

            migrationBuilder.DropIndex(
                name: "ix_stock_issues_signed_issue_id",
                schema: "inventory",
                table: "stock_issues");

            migrationBuilder.DropIndex(
                name: "ix_stock_issues_tenant_id_signed_issue_id",
                schema: "inventory",
                table: "stock_issues");

            migrationBuilder.DropColumn(
                name: "signed_issue_id",
                schema: "inventory",
                table: "stock_issues");
        }
    }
}
