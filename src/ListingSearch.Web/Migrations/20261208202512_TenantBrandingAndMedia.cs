using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ListingSearch.Web.Migrations
{
    /// <inheritdoc />
    public partial class TenantBrandingAndMedia : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BrandBackground",
                table: "Tenants",
                type: "nvarchar(7)",
                maxLength: 7,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BrandBorder",
                table: "Tenants",
                type: "nvarchar(7)",
                maxLength: 7,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BrandFooter",
                table: "Tenants",
                type: "nvarchar(7)",
                maxLength: 7,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BrandHeader",
                table: "Tenants",
                type: "nvarchar(7)",
                maxLength: 7,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BrandHeading",
                table: "Tenants",
                type: "nvarchar(7)",
                maxLength: 7,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BrandMuted",
                table: "Tenants",
                type: "nvarchar(7)",
                maxLength: 7,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BrandPrimary",
                table: "Tenants",
                type: "nvarchar(7)",
                maxLength: 7,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BrandSurfaceAlt",
                table: "Tenants",
                type: "nvarchar(7)",
                maxLength: 7,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BrandText",
                table: "Tenants",
                type: "nvarchar(7)",
                maxLength: 7,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FontPair",
                table: "Tenants",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LogoAlt",
                table: "Tenants",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "LogoMediaId",
                table: "Tenants",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Media",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    FileName = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ContentType = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Bytes = table.Column<long>(type: "bigint", nullable: false),
                    Width = table.Column<int>(type: "int", nullable: false),
                    Height = table.Column<int>(type: "int", nullable: false),
                    TenantId = table.Column<int>(type: "int", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Media", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Media_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Tenants_LogoMediaId",
                table: "Tenants",
                column: "LogoMediaId");

            migrationBuilder.CreateIndex(
                name: "IX_Media_FileName",
                table: "Media",
                column: "FileName",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Media_TenantId",
                table: "Media",
                column: "TenantId");

            migrationBuilder.AddForeignKey(
                name: "FK_Tenants_Media_LogoMediaId",
                table: "Tenants",
                column: "LogoMediaId",
                principalTable: "Media",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Tenants_Media_LogoMediaId",
                table: "Tenants");

            migrationBuilder.DropTable(
                name: "Media");

            migrationBuilder.DropIndex(
                name: "IX_Tenants_LogoMediaId",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "BrandBackground",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "BrandBorder",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "BrandFooter",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "BrandHeader",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "BrandHeading",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "BrandMuted",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "BrandPrimary",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "BrandSurfaceAlt",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "BrandText",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "FontPair",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "LogoAlt",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "LogoMediaId",
                table: "Tenants");
        }
    }
}
