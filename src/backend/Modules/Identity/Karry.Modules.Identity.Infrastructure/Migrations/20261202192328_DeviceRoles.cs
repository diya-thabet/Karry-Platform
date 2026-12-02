using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Identity.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class DeviceRoles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "role",
                schema: "identity",
                table: "devices",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "field");

            migrationBuilder.AddColumn<string>(
                name: "role",
                schema: "identity",
                table: "device_enrollments",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "field");

            migrationBuilder.AddCheckConstraint(
                name: "ck_devices_role",
                schema: "identity",
                table: "devices",
                sql: "role IN ('field', 'weighbridge')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_device_enrollments_role",
                schema: "identity",
                table: "device_enrollments",
                sql: "role IN ('field', 'weighbridge')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_devices_role",
                schema: "identity",
                table: "devices");

            migrationBuilder.DropCheckConstraint(
                name: "ck_device_enrollments_role",
                schema: "identity",
                table: "device_enrollments");

            migrationBuilder.DropColumn(
                name: "role",
                schema: "identity",
                table: "devices");

            migrationBuilder.DropColumn(
                name: "role",
                schema: "identity",
                table: "device_enrollments");
        }
    }
}
