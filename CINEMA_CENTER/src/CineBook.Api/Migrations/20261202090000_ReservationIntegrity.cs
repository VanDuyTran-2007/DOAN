using CineBook.Api.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CineBook.Api.Migrations;

[DbContext(typeof(CineBookDbContext))]
[Migration("20261202090000_ReservationIntegrity")]
public sealed class ReservationIntegrity : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE UNIQUE INDEX [UX_SeatHoldSeats_Showtime_Seat] ON dbo.[SeatHoldSeats] ([ShowtimeId], [SeatId]);
            CREATE UNIQUE INDEX [UX_BookingSeats_Active_Showtime_Seat] ON dbo.[BookingSeats] ([ShowtimeId], [SeatId]) WHERE [IsActive] = 1;
            CREATE INDEX [IX_SeatHolds_ExpiresAt] ON dbo.[SeatHolds] ([ExpiresAtUtc]);
            CREATE INDEX [IX_Showtimes_Room_Start] ON dbo.[Showtimes] ([AuditoriumId], [StartTimeUtc]) INCLUDE ([EndTimeUtc]);
            ALTER TABLE dbo.[Showtimes] ADD CONSTRAINT [CK_Showtimes_ValidInterval] CHECK ([StartTimeUtc] < [EndTimeUtc]);
            IF EXISTS (
                SELECT 1 FROM dbo.[Showtimes] a JOIN dbo.[Showtimes] b ON a.[AuditoriumId] = b.[AuditoriumId]
                AND a.[Id] <> b.[Id] AND a.[StartTimeUtc] < b.[EndTimeUtc] AND b.[StartTimeUtc] < a.[EndTimeUtc]
            ) THROW 51000, N'Suất chiếu bị chồng giờ.', 1;
            """);
        migrationBuilder.Sql("""
            CREATE TRIGGER dbo.[TR_Showtimes_NoOverlap] ON dbo.[Showtimes] AFTER INSERT, UPDATE AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS (
                    SELECT 1 FROM inserted a JOIN dbo.[Showtimes] b WITH (UPDLOCK, HOLDLOCK)
                    ON a.[AuditoriumId] = b.[AuditoriumId] AND a.[Id] <> b.[Id]
                    AND a.[StartTimeUtc] < b.[EndTimeUtc] AND b.[StartTimeUtc] < a.[EndTimeUtc]
                ) THROW 51000, N'Suất chiếu bị chồng giờ.', 1;
            END
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TRIGGER dbo.[TR_Showtimes_NoOverlap];
        ALTER TABLE dbo.[Showtimes] DROP CONSTRAINT [CK_Showtimes_ValidInterval];
        DROP INDEX [IX_Showtimes_Room_Start] ON dbo.[Showtimes];
        DROP INDEX [IX_SeatHolds_ExpiresAt] ON dbo.[SeatHolds];
        DROP INDEX [UX_BookingSeats_Active_Showtime_Seat] ON dbo.[BookingSeats];
        DROP INDEX [UX_SeatHoldSeats_Showtime_Seat] ON dbo.[SeatHoldSeats];
        """);
}
