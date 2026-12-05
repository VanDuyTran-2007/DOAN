using CineBook.Api.Data;
using System.Globalization;

namespace CineBook.Api.Services;

public sealed class TicketPricing(IConfiguration configuration)
{
    private readonly HashSet<string> additionalHolidays = (configuration.GetSection("CineBook:HolidayDates")
        .Get<string[]>() ?? []).ToHashSet(StringComparer.Ordinal);

    internal decimal BasePrice(Showtime showtime)
    {
        var day = showtime.StartTimeUtc.AddHours(7);
        var formatPrice = showtime.Format switch
        {
            "TwoD" => 85_000m, "ThreeD" => 120_000m, "IMAX" => 150_000m, "FourDX" => 170_000m,
            _ => showtime.BasePrice
        };
        // Fixed-date holidays use the holiday rate instead of the weekend rate.
        var holiday = (day.Month, day.Day) is (1, 1) or (4, 30) or (5, 1) or (9, 2) ||
            additionalHolidays.Contains(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        var surcharge = holiday ? 20_000m : day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? 10_000m : 0m;
        return formatPrice + surcharge;
    }
}
