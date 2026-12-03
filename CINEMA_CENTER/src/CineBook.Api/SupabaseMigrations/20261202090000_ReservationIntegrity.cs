using CineBook.Api.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CineBook.Api.SupabaseMigrations;

[DbContext(typeof(SupabaseDbContext))]
[Migration("20261202090000_ReservationIntegrity")]
public sealed class ReservationIntegrity : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE EXTENSION IF NOT EXISTS btree_gist WITH SCHEMA extensions;
        CREATE EXTENSION IF NOT EXISTS postgis WITH SCHEMA extensions;
        SET LOCAL search_path = pg_catalog, extensions, public;
        CREATE UNIQUE INDEX "UX_SeatHoldSeats_Showtime_Seat"
            ON cinebook."SeatHoldSeats" ("ShowtimeId", "SeatId");
        CREATE UNIQUE INDEX "UX_BookingSeats_Active_Showtime_Seat"
            ON cinebook."BookingSeats" ("ShowtimeId", "SeatId") WHERE "IsActive";
        CREATE INDEX "IX_SeatHolds_ExpiresAt" ON cinebook."SeatHolds" ("ExpiresAtUtc");
        ALTER TABLE cinebook."Showtimes"
            ADD CONSTRAINT "CK_Showtimes_ValidInterval" CHECK ("StartTimeUtc" < "EndTimeUtc"),
            ADD CONSTRAINT "EX_Showtimes_NoOverlap" EXCLUDE USING gist
                ("AuditoriumId" WITH =, tstzrange("StartTimeUtc", "EndTimeUtc", '[)') WITH &&);
        CREATE INDEX "IX_Cinemas_Geography" ON cinebook."Cinemas" USING gist
            ((extensions.ST_SetSRID(extensions.ST_MakePoint("Longitude", "Latitude"), 4326)::extensions.geography));
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP INDEX cinebook."IX_Cinemas_Geography";
        ALTER TABLE cinebook."Showtimes" DROP CONSTRAINT "EX_Showtimes_NoOverlap", DROP CONSTRAINT "CK_Showtimes_ValidInterval";
        DROP INDEX cinebook."IX_SeatHolds_ExpiresAt";
        DROP INDEX cinebook."UX_BookingSeats_Active_Showtime_Seat";
        DROP INDEX cinebook."UX_SeatHoldSeats_Showtime_Seat";
        """);
}
