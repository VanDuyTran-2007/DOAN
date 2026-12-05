using System.Runtime.InteropServices;
using CineBook.Models;
using CineBook.Services.Interfaces;
using CineBook.Services.Mock;
using Windows.Devices.Geolocation;

namespace CineBook.Services;

internal sealed class WindowsLocationService : ILocationService
{
    public IReadOnlyList<GeoLocation> Cities => MockData.Cities;

    public async Task<GeoLocation?> GetCurrentLocationAsync(CancellationToken ct = default)
    {
        try
        {
            if (await Geolocator.RequestAccessAsync().AsTask(ct) != GeolocationAccessStatus.Allowed)
                return null;

            var locator = new Geolocator { DesiredAccuracy = PositionAccuracy.Default };
            var position = await locator.GetGeopositionAsync(TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(8)).AsTask(ct);
            var point = position.Coordinate.Point.Position;
            var nearest = Cities.MinBy(city =>
                CinemaDistance.Kilometers(point.Latitude, point.Longitude, city.Latitude, city.Longitude));
            if (nearest is null || CinemaDistance.Kilometers(point.Latitude, point.Longitude, nearest.Latitude, nearest.Longitude) > 40)
                return null;

            return new GeoLocation(point.Latitude, point.Longitude, nearest.City);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or TimeoutException or COMException)
        {
            return null;
        }
    }
}
