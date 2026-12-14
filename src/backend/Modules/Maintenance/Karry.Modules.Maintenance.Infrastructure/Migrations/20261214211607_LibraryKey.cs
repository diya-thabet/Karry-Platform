using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Maintenance.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class LibraryKey : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "library_key",
                schema: "maintenance",
                table: "component_types",
                type: "character varying(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_component_types_tenant_id_library_key",
                schema: "maintenance",
                table: "component_types",
                columns: new[] { "tenant_id", "library_key" },
                unique: true,
                filter: "library_key IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_component_types_tenant_id_library_key",
                schema: "maintenance",
                table: "component_types");

            migrationBuilder.DropColumn(
                name: "library_key",
                schema: "maintenance",
                table: "component_types");
        }
    }
}
