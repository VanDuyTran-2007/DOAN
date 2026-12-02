using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CineBook.Api.SupabaseMigrations
{
    /// <inheritdoc />
    public partial class DesktopSessionsAndCinemaSources : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ExternalId",
                schema: "cinebook",
                table: "Cinemas",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "DesktopSessions",
                schema: "cinebook",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    UserVersion = table.Column<Guid>(type: "uuid", nullable: false),
                    RefreshHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ExpiresAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DesktopSessions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DesktopSessions_Users_UserId",
                        column: x => x.UserId,
                        principalSchema: "cinebook",
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Cinemas_BrandId_ExternalId",
                schema: "cinebook",
                table: "Cinemas",
                columns: new[] { "BrandId", "ExternalId" },
                unique: true,
                filter: "\"ExternalId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_DesktopSessions_ExpiresAtUtc",
                schema: "cinebook",
                table: "DesktopSessions",
                column: "ExpiresAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_DesktopSessions_UserId",
                schema: "cinebook",
                table: "DesktopSessions",
                column: "UserId");

            migrationBuilder.Sql("""
                ALTER TABLE cinebook."DesktopSessions" ENABLE ROW LEVEL SECURITY;
                REVOKE ALL ON cinebook."DesktopSessions" FROM anon, authenticated;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DesktopSessions",
                schema: "cinebook");

            migrationBuilder.DropIndex(
                name: "IX_Cinemas_BrandId_ExternalId",
                schema: "cinebook",
                table: "Cinemas");

            migrationBuilder.DropColumn(
                name: "ExternalId",
                schema: "cinebook",
                table: "Cinemas");
        }
    }
}
