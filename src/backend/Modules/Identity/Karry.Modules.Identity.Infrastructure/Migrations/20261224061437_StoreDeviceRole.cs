using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Identity.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class StoreDeviceRole : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_devices_role",
                schema: "identity",
                table: "devices");

            migrationBuilder.DropCheckConstraint(
                name: "ck_device_enrollments_role",
                schema: "identity",
                table: "device_enrollments");

            migrationBuilder.AddCheckConstraint(
                name: "ck_devices_role",
                schema: "identity",
                table: "devices",
                sql: "role IN ('field', 'weighbridge', 'store')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_device_enrollments_role",
                schema: "identity",
                table: "device_enrollments",
                sql: "role IN ('field', 'weighbridge', 'store')");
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
    }
}
