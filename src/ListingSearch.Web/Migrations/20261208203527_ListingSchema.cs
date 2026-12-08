using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ListingSearch.Web.Migrations
{
    /// <inheritdoc />
    public partial class ListingSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ListingSources",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Code = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ProviderKind = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    IsSample = table.Column<bool>(type: "bit", nullable: false),
                    Enabled = table.Column<bool>(type: "bit", nullable: false),
                    SyncIntervalMinutes = table.Column<int>(type: "int", nullable: false),
                    ModificationCursorUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    LastSyncStartedUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    LastSuccessfulSyncUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    LastReconcileUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    SyncLockUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    LastError = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    MediaMode = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    DisplayableStatuses = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    MaxDataAgeHours = table.Column<int>(type: "int", nullable: true),
                    MaxResultsPerSearch = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ListingSources", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Listings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SourceId = table.Column<int>(type: "int", nullable: false),
                    ListingKey = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ListingId = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    StandardStatus = table.Column<string>(type: "nvarchar(24)", maxLength: 24, nullable: false),
                    PropertyType = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: true),
                    PropertySubType = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: true),
                    ListPrice = table.Column<decimal>(type: "decimal(14,2)", precision: 14, scale: 2, nullable: false),
                    OriginalListPrice = table.Column<decimal>(type: "decimal(14,2)", precision: 14, scale: 2, nullable: true),
                    ClosePrice = table.Column<decimal>(type: "decimal(14,2)", precision: 14, scale: 2, nullable: true),
                    CloseDate = table.Column<DateTime>(type: "datetime2", nullable: true),
                    OnMarketDate = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ModificationTimestamp = table.Column<DateTime>(type: "datetime2", nullable: false),
                    StreetNumber = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                    StreetName = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                    UnitNumber = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                    UnparsedAddress = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    City = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    StateOrProvince = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                    PostalCode = table.Column<string>(type: "nvarchar(12)", maxLength: 12, nullable: true),
                    CountyOrParish = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: true),
                    SubdivisionName = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                    Latitude = table.Column<double>(type: "float", nullable: true),
                    Longitude = table.Column<double>(type: "float", nullable: true),
                    BedroomsTotal = table.Column<int>(type: "int", nullable: true),
                    BathroomsFull = table.Column<int>(type: "int", nullable: true),
                    BathroomsHalf = table.Column<int>(type: "int", nullable: true),
                    BathroomsTotalDecimal = table.Column<decimal>(type: "decimal(5,1)", precision: 5, scale: 1, nullable: true),
                    LivingArea = table.Column<int>(type: "int", nullable: true),
                    LotSizeAcres = table.Column<decimal>(type: "decimal(12,4)", precision: 12, scale: 4, nullable: true),
                    YearBuilt = table.Column<int>(type: "int", nullable: true),
                    StoriesTotal = table.Column<int>(type: "int", nullable: true),
                    GarageSpaces = table.Column<int>(type: "int", nullable: true),
                    WaterfrontYN = table.Column<bool>(type: "bit", nullable: false),
                    PoolPrivateYN = table.Column<bool>(type: "bit", nullable: false),
                    NewConstructionYN = table.Column<bool>(type: "bit", nullable: false),
                    PublicRemarks = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Directions = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    ListOfficeName = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: true),
                    ListOfficeMlsId = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: true),
                    ListOfficePhone = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                    ListAgentFullName = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: true),
                    ListAgentMlsId = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: true),
                    CoListOfficeName = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: true),
                    CoListAgentFullName = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: true),
                    BuyerOfficeName = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: true),
                    VirtualTourURLUnbranded = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    InternetEntireListingDisplayYN = table.Column<bool>(type: "bit", nullable: false),
                    InternetAddressDisplayYN = table.Column<bool>(type: "bit", nullable: false),
                    TaxAnnualAmount = table.Column<decimal>(type: "decimal(14,2)", precision: 14, scale: 2, nullable: true),
                    AssociationFee = table.Column<decimal>(type: "decimal(14,2)", precision: 14, scale: 2, nullable: true),
                    AssociationFeeFrequency = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                    Details = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    PhotoCount = table.Column<int>(type: "int", nullable: false),
                    PrimaryPhotoUrl = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    Removed = table.Column<bool>(type: "bit", nullable: false),
                    FirstSeenUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastSeenUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    TypeBucket = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    PriceReduced = table.Column<bool>(type: "bit", nullable: false),
                    AddressSlug = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Listings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Listings_ListingSources_SourceId",
                        column: x => x.SourceId,
                        principalTable: "ListingSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SyncRuns",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SourceId = table.Column<int>(type: "int", nullable: false),
                    StartedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    FinishedUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Outcome = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    Fetched = table.Column<int>(type: "int", nullable: false),
                    Inserted = table.Column<int>(type: "int", nullable: false),
                    Updated = table.Column<int>(type: "int", nullable: false),
                    Removed = table.Column<int>(type: "int", nullable: false),
                    Requests = table.Column<int>(type: "int", nullable: false),
                    Error = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SyncRuns", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SyncRuns_ListingSources_SourceId",
                        column: x => x.SourceId,
                        principalTable: "ListingSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TenantSources",
                columns: table => new
                {
                    TenantId = table.Column<int>(type: "int", nullable: false),
                    SourceId = table.Column<int>(type: "int", nullable: false),
                    Priority = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TenantSources", x => new { x.TenantId, x.SourceId });
                    table.ForeignKey(
                        name: "FK_TenantSources_ListingSources_SourceId",
                        column: x => x.SourceId,
                        principalTable: "ListingSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_TenantSources_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ListingMedia",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ListingId = table.Column<int>(type: "int", nullable: false),
                    Order = table.Column<int>(type: "int", nullable: false),
                    Url = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    Caption = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    Width = table.Column<int>(type: "int", nullable: true),
                    Height = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ListingMedia", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ListingMedia_Listings_ListingId",
                        column: x => x.ListingId,
                        principalTable: "Listings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "OpenHouses",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ListingId = table.Column<int>(type: "int", nullable: false),
                    OpenHouseKey = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    StartUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    EndUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Remarks = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OpenHouses", x => x.Id);
                    table.ForeignKey(
                        name: "FK_OpenHouses_Listings_ListingId",
                        column: x => x.ListingId,
                        principalTable: "Listings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ListingMedia_ListingId_Order",
                table: "ListingMedia",
                columns: new[] { "ListingId", "Order" });

            migrationBuilder.CreateIndex(
                name: "IX_Listings_Latitude_Longitude",
                table: "Listings",
                columns: new[] { "Latitude", "Longitude" });

            migrationBuilder.CreateIndex(
                name: "IX_Listings_ModificationTimestamp",
                table: "Listings",
                column: "ModificationTimestamp");

            migrationBuilder.CreateIndex(
                name: "IX_Listings_SourceId_City",
                table: "Listings",
                columns: new[] { "SourceId", "City" });

            migrationBuilder.CreateIndex(
                name: "IX_Listings_SourceId_ListingId",
                table: "Listings",
                columns: new[] { "SourceId", "ListingId" });

            migrationBuilder.CreateIndex(
                name: "IX_Listings_SourceId_ListingKey",
                table: "Listings",
                columns: new[] { "SourceId", "ListingKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Listings_SourceId_PostalCode",
                table: "Listings",
                columns: new[] { "SourceId", "PostalCode" });

            migrationBuilder.CreateIndex(
                name: "IX_Listings_SourceId_StandardStatus_ListPrice",
                table: "Listings",
                columns: new[] { "SourceId", "StandardStatus", "ListPrice" });

            migrationBuilder.CreateIndex(
                name: "IX_ListingSources_Code",
                table: "ListingSources",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OpenHouses_EndUtc",
                table: "OpenHouses",
                column: "EndUtc");

            migrationBuilder.CreateIndex(
                name: "IX_OpenHouses_ListingId_OpenHouseKey",
                table: "OpenHouses",
                columns: new[] { "ListingId", "OpenHouseKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SyncRuns_SourceId_StartedUtc",
                table: "SyncRuns",
                columns: new[] { "SourceId", "StartedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_TenantSources_SourceId",
                table: "TenantSources",
                column: "SourceId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ListingMedia");

            migrationBuilder.DropTable(
                name: "OpenHouses");

            migrationBuilder.DropTable(
                name: "SyncRuns");

            migrationBuilder.DropTable(
                name: "TenantSources");

            migrationBuilder.DropTable(
                name: "Listings");

            migrationBuilder.DropTable(
                name: "ListingSources");
        }
    }
}
