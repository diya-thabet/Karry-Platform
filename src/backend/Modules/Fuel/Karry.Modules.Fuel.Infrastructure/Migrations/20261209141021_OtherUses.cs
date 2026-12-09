using System;
using Karry.BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Fuel.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class OtherUses : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "other_uses",
                schema: "fuel",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    storage_id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    counterparty = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    litres = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    totalizer_before = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    totalizer_after = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    photo_before = table.Column<string>(type: "character varying(71)", maxLength: 71, nullable: false),
                    photo_after = table.Column<string>(type: "character varying(71)", maxLength: 71, nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    flags = table.Column<string>(type: "jsonb", nullable: false),
                    signer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    envelope_id = table.Column<Guid>(type: "uuid", nullable: false),
                    command_id = table.Column<Guid>(type: "uuid", nullable: false),
                    record_hash = table.Column<string>(type: "character varying(71)", maxLength: 71, nullable: false),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_other_uses", x => x.id);
                    table.CheckConstraint("ck_other_uses_values", "litres > 0 AND totalizer_before >= 0 AND totalizer_after >= 0");
                    table.ForeignKey(
                        name: "fk_other_uses_storages_storage_id",
                        column: x => x.storage_id,
                        principalSchema: "fuel",
                        principalTable: "storages",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "other_use_decisions",
                schema: "fuel",
                columns: table => new
                {
                    other_use_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    storage_id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    verdict = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    decided_by = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_other_use_decisions", x => x.other_use_id);
                    table.ForeignKey(
                        name: "fk_other_use_decisions_other_uses_other_use_id",
                        column: x => x.other_use_id,
                        principalSchema: "fuel",
                        principalTable: "other_uses",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_other_use_decisions_tenant_id",
                schema: "fuel",
                table: "other_use_decisions",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_other_uses_storage_id",
                schema: "fuel",
                table: "other_uses",
                column: "storage_id");

            migrationBuilder.CreateIndex(
                name: "ix_other_uses_tenant_id",
                schema: "fuel",
                table: "other_uses",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_other_uses_tenant_id_storage_id_at",
                schema: "fuel",
                table: "other_uses",
                columns: new[] { "tenant_id", "storage_id", "at" });

            // Hand-written (reviewed): tenant data; a signed other use and a decision on it are evidence, so both are append-only (ADR-0046).
            migrationBuilder.EnableTenantRls("fuel", "other_uses");
            migrationBuilder.EnableTenantRls("fuel", "other_use_decisions");
            migrationBuilder.Sql("""
                CREATE TRIGGER other_uses_no_update_delete BEFORE UPDATE OR DELETE ON fuel.other_uses
                  FOR EACH ROW EXECUTE FUNCTION fuel.reject_history_change();
                CREATE TRIGGER other_uses_no_truncate BEFORE TRUNCATE ON fuel.other_uses
                  FOR EACH STATEMENT EXECUTE FUNCTION fuel.reject_history_change();
                REVOKE UPDATE, DELETE, TRUNCATE ON fuel.other_uses FROM karry_app;
                CREATE TRIGGER other_use_decisions_no_update_delete BEFORE UPDATE OR DELETE ON fuel.other_use_decisions
                  FOR EACH ROW EXECUTE FUNCTION fuel.reject_history_change();
                CREATE TRIGGER other_use_decisions_no_truncate BEFORE TRUNCATE ON fuel.other_use_decisions
                  FOR EACH STATEMENT EXECUTE FUNCTION fuel.reject_history_change();
                REVOKE UPDATE, DELETE, TRUNCATE ON fuel.other_use_decisions FROM karry_app;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "other_use_decisions",
                schema: "fuel");

            migrationBuilder.DropTable(
                name: "other_uses",
                schema: "fuel");
        }
    }
}
