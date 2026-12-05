using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CineBook.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace CineBook.Api.Services;

public interface ICinemaProvider
{
    string BrandId { get; }
    Task<IReadOnlyList<ExternalCinema>> ReadAsync(CancellationToken ct);
}

public sealed record ExternalCinema(string ExternalId, string Name, string Address, string City,
    string District, double Latitude, double Longitude);

internal sealed class JsonCinemaProvider(string brandId, string path) : ICinemaProvider
{
    public string BrandId => brandId;

    public async Task<IReadOnlyList<ExternalCinema>> ReadAsync(CancellationToken ct)
    {
        await using var file = File.OpenRead(path);
        if (file.Length > 2_000_000) throw new InvalidDataException("Tệp danh sách rạp vượt quá 2 MB.");
        return await JsonSerializer.DeserializeAsync<ExternalCinema[]>(file, new JsonSerializerOptions(JsonSerializerDefaults.Web), ct)
            ?? throw new InvalidDataException("Tệp danh sách rạp trống.");
    }
}

internal sealed class CinemaSync(CineBookDbContext db)
{
    internal async Task<int> ImportAsync(ICinemaProvider provider, CancellationToken ct)
    {
        if (!await db.Brands.AnyAsync(brand => brand.Id == provider.BrandId, ct))
            throw new InvalidDataException("Mã hãng rạp chưa có trong CineBook.");

        var rows = await provider.ReadAsync(ct);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (row is null || string.IsNullOrWhiteSpace(row.ExternalId) || row.ExternalId.Length > 128 ||
                row.ExternalId != row.ExternalId.Trim() || !ids.Add(row.ExternalId) ||
                string.IsNullOrWhiteSpace(row.Name) || string.IsNullOrWhiteSpace(row.City) ||
                !double.IsFinite(row.Latitude) || row.Latitude is < -90 or > 90 ||
                !double.IsFinite(row.Longitude) || row.Longitude is < -180 or > 180)
                throw new InvalidDataException("Danh sách rạp chứa bản ghi không hợp lệ hoặc trùng mã.");
        }

        var existing = await db.Cinemas.Where(c => c.BrandId == provider.BrandId && c.ExternalId != null)
            .ToDictionaryAsync(c => c.ExternalId!, ct);
        foreach (var row in rows)
        {
            if (!existing.TryGetValue(row.ExternalId, out var cinema))
            {
                // Stable identity derived from the brand and the source's external identifier.
                var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{provider.BrandId}\n{row.ExternalId}"));
                cinema = new Cinema { Id = "ext-" + Convert.ToHexStringLower(hash), BrandId = provider.BrandId, ExternalId = row.ExternalId };
                db.Cinemas.Add(cinema);
            }
            cinema.Name = row.Name.Trim();
            cinema.Address = row.Address?.Trim() ?? "";
            cinema.City = row.City.Trim();
            cinema.District = row.District?.Trim() ?? "";
            cinema.Latitude = row.Latitude;
            cinema.Longitude = row.Longitude;
        }
        await db.SaveChangesAsync(ct);
        return rows.Count;
    }
}
