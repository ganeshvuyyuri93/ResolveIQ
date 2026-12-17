using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace ResolveIQ.Infrastructure.Persistence;

/// <summary>
/// Used only by `dotnet ef` tooling. Resolves the same database as the API: RESOLVEIQ_DB, else
/// RESOLVEIQ_DATA_DIR/resolveiq.db, else ./data/resolveiq.db relative to the startup project (EF's working directory).
/// </summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("RESOLVEIQ_DB");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            var dataDir = Environment.GetEnvironmentVariable("RESOLVEIQ_DATA_DIR");
            if (string.IsNullOrWhiteSpace(dataDir)) dataDir = Path.Combine(Directory.GetCurrentDirectory(), "data");
            Directory.CreateDirectory(dataDir);
            connectionString = $"Data Source={Path.Combine(dataDir, "resolveiq.db")}";
        }
        return new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connectionString).Options);
    }
}
