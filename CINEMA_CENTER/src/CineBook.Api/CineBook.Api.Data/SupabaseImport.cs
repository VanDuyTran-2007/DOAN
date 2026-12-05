using System.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace CineBook.Api.Data;

internal static class SupabaseImport
{
    internal static async Task RunAsync(string sqlServer, string supabase)
    {
        var sourceOptions = new DbContextOptionsBuilder<CineBookDbContext>().UseSqlServer(sqlServer);
        var targetOptions = new DbContextOptionsBuilder<SupabaseDbContext>();
        SupabaseDbContext.Configure(targetOptions, supabase);
        await using var source = new CineBookDbContext(sourceOptions.Options);
        await using var target = new SupabaseDbContext(targetOptions.Options);

        if ((await source.Database.GetPendingMigrationsAsync()).Any())
            throw new InvalidOperationException("SQL Server nguồn cần chạy hết migration CineBook trước khi chuyển.");

        await target.Database.MigrateAsync();
        await using var sourceTransaction = await source.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        await using var targetTransaction = await target.Database.BeginTransactionAsync();
        // Serialize imports to the same schema so the empty-target check and copy stay atomic.
        await target.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(208519, 1)");
        var passwords = new AccountPasswords(new PasswordHasher<User>());
        var counts = new List<(string Table, int Rows)>();

        await CopyAsync(source.Brands, target.Brands);
        await CopyAsync(source.Cinemas, target.Cinemas);
        await CopyAsync(source.Auditoriums, target.Auditoriums);
        await CopyAsync(source.Movies, target.Movies);
        await CopyAsync(source.Genres, target.Genres);
        await CopyAsync(source.MovieGenres, target.MovieGenres);
        await CopyAsync(source.MovieCast, target.MovieCast);
        await CopyAsync(source.Showtimes, target.Showtimes, row =>
        {
            row.StartTimeUtc = AsUtc(row.StartTimeUtc);
            row.EndTimeUtc = AsUtc(row.EndTimeUtc);
        });
        await CopyAsync(source.Seats, target.Seats);
        await CopyAsync(source.Users, target.Users, row =>
        {
            row.CreatedAtUtc = AsUtc(row.CreatedAtUtc);
            if (row.AvatarCooldownUntilUtc is { } cooldown)
                row.AvatarCooldownUntilUtc = AsUtc(cooldown);
            row.Version = [];
            row.SessionVersion = Guid.NewGuid();
            const string legacyPrefix = "PLAIN:";
            if (row.PasswordHash.StartsWith(legacyPrefix, StringComparison.OrdinalIgnoreCase))
                row.PasswordHash = passwords.Hash(row, row.PasswordHash[legacyPrefix.Length..]);
        });
        await CopyAsync(source.ExternalLogins, target.ExternalLogins);
        await CopyAsync(source.Combos, target.Combos);
        await CopyAsync(source.SeatHolds, target.SeatHolds, row =>
        {
            row.CreatedAtUtc = AsUtc(row.CreatedAtUtc);
            row.ExpiresAtUtc = AsUtc(row.ExpiresAtUtc);
        });
        await CopyAsync(source.SeatHoldSeats, target.SeatHoldSeats);
        await CopyAsync(source.Bookings, target.Bookings, row =>
        {
            row.CreatedAtUtc = AsUtc(row.CreatedAtUtc);
            row.ExpiresAtUtc = AsUtc(row.ExpiresAtUtc);
        });
        await CopyAsync(source.BookingSeats, target.BookingSeats);
        await CopyAsync(source.BookingCombos, target.BookingCombos);
        await CopyAsync(source.Vouchers, target.Vouchers, row =>
        {
            row.StartsAtUtc = AsUtc(row.StartsAtUtc);
            row.EndsAtUtc = AsUtc(row.EndsAtUtc);
        });
        await sourceTransaction.CommitAsync();
        await targetTransaction.CommitAsync();
        foreach (var (table, rows) in counts)
            Console.WriteLine($"{table}: {rows}");

        async Task CopyAsync<TEntity>(DbSet<TEntity> input, DbSet<TEntity> output, Action<TEntity>? prepare = null)
            where TEntity : class
        {
            var table = typeof(TEntity).Name;
            if (await output.AnyAsync())
                throw new InvalidOperationException($"Supabase đã có dữ liệu trong bảng {table}. Dùng dự án đích trống.");

            const int batchSize = 250;
            var batch = new List<TEntity>(batchSize);
            var count = 0;
            await foreach (var row in input.AsNoTracking().AsAsyncEnumerable())
            {
                prepare?.Invoke(row);
                batch.Add(row);
                count++;
                if (batch.Count == batchSize)
                    await SaveBatchAsync();
            }
            if (batch.Count > 0)
                await SaveBatchAsync();
            if (await output.CountAsync() != count)
                throw new InvalidOperationException($"Số dòng của bảng {table} không khớp.");
            counts.Add((table, count));

            async Task SaveBatchAsync()
            {
                output.AddRange(batch);
                await target.SaveChangesAsync();
                target.ChangeTracker.Clear();
                batch.Clear();
            }
        }
    }

    private static DateTime AsUtc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
}
