using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karry.Modules.Weighbridge.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CustomerSignature : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "customer_signature",
                schema: "weighbridge",
                table: "scale_tickets",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "customer_signature",
                schema: "weighbridge",
                table: "scale_tickets");
        }
    }
}
