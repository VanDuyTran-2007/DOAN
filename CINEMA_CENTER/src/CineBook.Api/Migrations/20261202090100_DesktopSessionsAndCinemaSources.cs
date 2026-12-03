using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CineBook.Api.Migrations
{
    /// <inheritdoc />
    public partial class DesktopSessionsAndCinemaSources : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ExternalId",
                table: "Cinemas",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "DesktopSessions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    UserVersion = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RefreshHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ExpiresAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DesktopSessions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DesktopSessions_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Cinemas_BrandId_ExternalId",
                table: "Cinemas",
                columns: new[] { "BrandId", "ExternalId" },
                unique: true,
                filter: "[ExternalId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_DesktopSessions_ExpiresAtUtc",
                table: "DesktopSessions",
                column: "ExpiresAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_DesktopSessions_UserId",
                table: "DesktopSessions",
                column: "UserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DesktopSessions");

            migrationBuilder.DropIndex(
                name: "IX_Cinemas_BrandId_ExternalId",
                table: "Cinemas");

            migrationBuilder.DropColumn(
                name: "ExternalId",
                table: "Cinemas");
        }
    }
}
