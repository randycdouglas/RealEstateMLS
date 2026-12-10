using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ListingSearch.Web.Migrations
{
    /// <inheritdoc />
    public partial class ComplianceProfile : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ExtraDisclaimer",
                table: "Tenants",
                type: "nvarchar(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "AllowFeatureOwnListingsFirst",
                table: "ListingSources",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "AttributionOnDetail",
                table: "ListingSources",
                type: "nvarchar(24)",
                maxLength: 24,
                nullable: false,
                defaultValue: "None");

            migrationBuilder.AddColumn<string>(
                name: "AttributionOnResults",
                table: "ListingSources",
                type: "nvarchar(24)",
                maxLength: 24,
                nullable: false,
                defaultValue: "None");

            migrationBuilder.AddColumn<string>(
                name: "CopyrightText",
                table: "ListingSources",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DisclaimerText",
                table: "ListingSources",
                type: "nvarchar(3000)",
                maxLength: 3000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MlsDisplayName",
                table: "ListingSources",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MlsLogoMediaId",
                table: "ListingSources",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "RequireBrokerageNameOnEveryPage",
                table: "ListingSources",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "ShowFairHousingMark",
                table: "ListingSources",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "ShowLastUpdated",
                table: "ListingSources",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ShowListingIdLabel",
                table: "ListingSources",
                type: "nvarchar(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ShowSourceOnListings",
                table: "ListingSources",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "SoldDisplayMonths",
                table: "ListingSources",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ListAgentEmail",
                table: "Listings",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ListAgentPreferredPhone",
                table: "Listings",
                type: "nvarchar(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ListingSources_MlsLogoMediaId",
                table: "ListingSources",
                column: "MlsLogoMediaId");

            migrationBuilder.AddForeignKey(
                name: "FK_ListingSources_Media_MlsLogoMediaId",
                table: "ListingSources",
                column: "MlsLogoMediaId",
                principalTable: "Media",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ListingSources_Media_MlsLogoMediaId",
                table: "ListingSources");

            migrationBuilder.DropIndex(
                name: "IX_ListingSources_MlsLogoMediaId",
                table: "ListingSources");

            migrationBuilder.DropColumn(
                name: "ExtraDisclaimer",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "AllowFeatureOwnListingsFirst",
                table: "ListingSources");

            migrationBuilder.DropColumn(
                name: "AttributionOnDetail",
                table: "ListingSources");

            migrationBuilder.DropColumn(
                name: "AttributionOnResults",
                table: "ListingSources");

            migrationBuilder.DropColumn(
                name: "CopyrightText",
                table: "ListingSources");

            migrationBuilder.DropColumn(
                name: "DisclaimerText",
                table: "ListingSources");

            migrationBuilder.DropColumn(
                name: "MlsDisplayName",
                table: "ListingSources");

            migrationBuilder.DropColumn(
                name: "MlsLogoMediaId",
                table: "ListingSources");

            migrationBuilder.DropColumn(
                name: "RequireBrokerageNameOnEveryPage",
                table: "ListingSources");

            migrationBuilder.DropColumn(
                name: "ShowFairHousingMark",
                table: "ListingSources");

            migrationBuilder.DropColumn(
                name: "ShowLastUpdated",
                table: "ListingSources");

            migrationBuilder.DropColumn(
                name: "ShowListingIdLabel",
                table: "ListingSources");

            migrationBuilder.DropColumn(
                name: "ShowSourceOnListings",
                table: "ListingSources");

            migrationBuilder.DropColumn(
                name: "SoldDisplayMonths",
                table: "ListingSources");

            migrationBuilder.DropColumn(
                name: "ListAgentEmail",
                table: "Listings");

            migrationBuilder.DropColumn(
                name: "ListAgentPreferredPhone",
                table: "Listings");
        }
    }
}
