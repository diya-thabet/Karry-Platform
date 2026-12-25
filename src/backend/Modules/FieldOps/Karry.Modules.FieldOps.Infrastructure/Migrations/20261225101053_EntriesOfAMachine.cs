using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.FieldOps.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class EntriesOfAMachine : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_shift_entries_tenant_id_asset_id_shift_date",
                schema: "fieldops",
                table: "shift_entries",
                columns: new[] { "tenant_id", "asset_id", "shift_date" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_shift_entries_tenant_id_asset_id_shift_date",
                schema: "fieldops",
                table: "shift_entries");
        }
    }
}
