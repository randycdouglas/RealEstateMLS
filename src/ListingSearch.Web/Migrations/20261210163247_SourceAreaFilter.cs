using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ListingSearch.Web.Migrations
{
    /// <inheritdoc />
    public partial class SourceAreaFilter : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CountyOrParishFilter",
                table: "ListingSources",
                type: "nvarchar(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SyncedCountyOrParishFilter",
                table: "ListingSources",
                type: "nvarchar(2000)",
                maxLength: 2000,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CountyOrParishFilter",
                table: "ListingSources");

            migrationBuilder.DropColumn(
                name: "SyncedCountyOrParishFilter",
                table: "ListingSources");
        }
    }
}
