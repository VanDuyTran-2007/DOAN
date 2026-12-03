using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace CineBook.Api.Data;

public sealed class SupabaseDbContext(DbContextOptions<SupabaseDbContext> options) : CineBookDbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => ConfigureModel(modelBuilder, postgres: true);

    internal static void Configure(DbContextOptionsBuilder options, string connectionString) =>
        options.UseNpgsql(connectionString, postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", "cinebook"));
}

public sealed class SupabaseDesignTimeFactory : IDesignTimeDbContextFactory<SupabaseDbContext>
{
    public SupabaseDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<SupabaseDbContext>();
        SupabaseDbContext.Configure(options, "Host=localhost;Database=postgres");
        return new(options.Options);
    }
}

public sealed class SqlServerDesignTimeFactory : IDesignTimeDbContextFactory<CineBookDbContext>
{
    public CineBookDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<CineBookDbContext>();
        options.UseSqlServer(@"Server=(localdb)\MSSQLLocalDB;Database=CineBookDB;Integrated Security=true");
        return new(options.Options);
    }
}
