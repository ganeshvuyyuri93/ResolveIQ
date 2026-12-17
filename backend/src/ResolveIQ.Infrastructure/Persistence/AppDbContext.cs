using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ResolveIQ.Application.Abstractions;
using ResolveIQ.Domain;

namespace ResolveIQ.Infrastructure.Persistence;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options), IAppDbContext
{
    public DbSet<Incident> Incidents => Set<Incident>();
    public DbSet<Investigation> Investigations => Set<Investigation>();
    public DbSet<ResolutionFeedback> Feedback => Set<ResolutionFeedback>();
    public DbSet<MemoryOutboxItem> MemoryOutbox => Set<MemoryOutboxItem>();

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Incident>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Reference).IsUnique();
            e.HasIndex(x => x.Fingerprint);
            e.HasIndex(x => x.CreatedAtUtc);
            e.Property(x => x.Reference).HasMaxLength(40).IsRequired();
            e.Property(x => x.Title).HasMaxLength(200);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.MemorySyncStatus).HasConversion<string>().HasMaxLength(20);
            e.Ignore(x => x.CurrentFeedback);
            JsonColumn(e.Property(x => x.Signatures));
            JsonColumn(e.Property(x => x.UncertainFields));
            e.HasMany(x => x.Investigations).WithOne().HasForeignKey(x => x.IncidentId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Feedback).WithOne().HasForeignKey(x => x.IncidentId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Investigation>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.IncidentId, x.CreatedAtUtc });
            e.Property(x => x.MemoryState).HasConversion<string>().HasMaxLength(30);
            JsonColumn(e.Property(x => x.Result));
            JsonColumn(e.Property(x => x.Evidence));
        });

        b.Entity<ResolutionFeedback>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.IncidentId, x.Version }).IsUnique();
            e.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(20);
            e.Ignore(x => x.IsCurrent);
            e.Ignore(x => x.IsVerifiedResolution);
            JsonColumn(e.Property(x => x.AttemptedSteps));
        });

        b.Entity<MemoryOutboxItem>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.IdempotencyKey).IsUnique();
            e.HasIndex(x => new { x.Status, x.NextAttemptAtUtc });
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            JsonColumn(e.Property(x => x.Tags));
        });
    }

    private static void JsonColumn<T>(PropertyBuilder<T> property) where T : class
    {
        property.HasConversion(
                v => JsonSerializer.Serialize(v, Json),
                v => JsonSerializer.Deserialize<T>(v, Json)!,
                new ValueComparer<T>(
                    (a, c) => JsonSerializer.Serialize(a, Json) == JsonSerializer.Serialize(c, Json),
                    v => JsonSerializer.Serialize(v, Json).GetHashCode(),
                    v => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(v, Json), Json)!))
            .HasColumnType("TEXT");
    }
}
