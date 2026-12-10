using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ListingSearch.Web.Migrations
{
    /// <inheritdoc />
    public partial class TenantOfficeAndLeaseFrequency : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "OfficeMlsIds",
                table: "Tenants",
                type: "nvarchar(400)",
                maxLength: 400,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LeaseAmountFrequency",
                table: "Listings",
                type: "nvarchar(40)",
                maxLength: 40,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "OfficeMlsIds",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "LeaseAmountFrequency",
                table: "Listings");
        }
    }
}
