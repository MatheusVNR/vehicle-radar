using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace VehicleRadar.Infrastructure;

public sealed class RadarDbContext(DbContextOptions<RadarDbContext> options) : IdentityDbContext<IdentityUser>(options)
{
    public DbSet<CollectionSource> Sources => Set<CollectionSource>();
    public DbSet<CollectionRun> Runs => Set<CollectionRun>();
    public DbSet<Vehicle> Vehicles => Set<Vehicle>();
    public DbSet<Listing> Listings => Set<Listing>();
    public DbSet<ListingHistory> ListingHistory => Set<ListingHistory>();
    public DbSet<DuplicateCandidate> DuplicateCandidates => Set<DuplicateCandidate>();
    public DbSet<ReferencePrice> ReferencePrices => Set<ReferencePrice>();
    public DbSet<Favorite> Favorites => Set<Favorite>();
    public DbSet<SavedSearch> SavedSearches => Set<SavedSearch>();
    public DbSet<Alert> Alerts => Set<Alert>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model);
        model.HasPostgresExtension("pg_trgm");

        var sources = model.Entity<CollectionSource>();
        sources.Property(x => x.Name).HasMaxLength(160);
        sources.Property(x => x.Provider).HasMaxLength(80);
        sources.Property(x => x.ConfigurationJson).HasColumnType("jsonb");
        sources.HasIndex(x => x.Name).IsUnique();
        sources.HasIndex(x => new { x.IsEnabled, x.NextRunAt });

        var runs = model.Entity<CollectionRun>();
        runs.HasOne(x => x.Source).WithMany().HasForeignKey(x => x.SourceId).OnDelete(DeleteBehavior.Restrict);
        runs.HasIndex(x => new { x.SourceId, x.RequestedAt });
        runs.HasIndex(x => new { x.Status, x.RequestedAt });
        runs.HasIndex(x => x.SourceId).IsUnique().HasFilter("\"Status\" IN (0, 1)");

        var listings = model.Entity<Listing>();
        listings.Property(x => x.RawJson).HasColumnType("jsonb");
        listings.Property(x => x.EvidenceJson).HasColumnType("jsonb");
        listings.Property(x => x.ExternalId).HasMaxLength(512);
        listings.Property(x => x.Price).HasPrecision(14, 2);
        listings.Property(x => x.InitialPrice).HasPrecision(14, 2);
        listings.Property(x => x.LowestPrice).HasPrecision(14, 2);
        listings.Property(x => x.HighestPrice).HasPrecision(14, 2);
        listings.Property(x => x.PreviousPrice).HasPrecision(14, 2);
        listings.Property(x => x.LastKnownPrice).HasPrecision(14, 2);
        listings.Property(x => x.ReferenceAmount).HasPrecision(14, 2);
        listings.Property(x => x.ReferenceDifferencePercent).HasPrecision(16, 2);
        listings.HasOne(x => x.Source).WithMany().HasForeignKey(x => x.SourceId).OnDelete(DeleteBehavior.Restrict);
        listings.HasOne(x => x.Vehicle).WithMany(x => x.Listings).HasForeignKey(x => x.VehicleId).OnDelete(DeleteBehavior.Restrict);
        listings.HasOne<ReferencePrice>().WithMany().HasForeignKey(x => x.ReferencePriceId).OnDelete(DeleteBehavior.SetNull);
        listings.HasIndex(x => new { x.SourceId, x.ExternalId }).IsUnique();
        listings.HasIndex(x => new { x.SourceId, x.Status, x.LastSeenAt });
        listings.HasIndex(x => new { x.BrandKey, x.ModelKey, x.ModelYear });
        listings.HasIndex(x => x.OriginalUrl);
        listings.HasIndex(x => new { x.Status, x.Price });
        listings.HasIndex(x => new { x.Status, x.CommercialScore });
        listings.HasIndex(x => new { x.Status, x.FirstSeenAt });
        listings.HasIndex(x => x.SearchText).HasMethod("gin").HasOperators("gin_trgm_ops");

        var history = model.Entity<ListingHistory>();
        history.Property(x => x.Price).HasPrecision(14, 2);
        history.Property(x => x.RawJson).HasColumnType("jsonb");
        history.HasOne<Listing>().WithMany(x => x.History).HasForeignKey(x => x.ListingId);
        history.HasOne<CollectionRun>().WithMany().HasForeignKey(x => x.RunId).OnDelete(DeleteBehavior.Restrict);
        history.HasIndex(x => new { x.ListingId, x.ObservedAt });
        history.HasIndex(x => new { x.ListingId, x.RunId }).IsUnique();

        var duplicates = model.Entity<DuplicateCandidate>();
        duplicates.Property(x => x.Confidence).HasPrecision(4, 3);
        duplicates.HasOne(x => x.Listing).WithMany().HasForeignKey(x => x.ListingId).OnDelete(DeleteBehavior.Restrict);
        duplicates.HasOne(x => x.OtherListing).WithMany().HasForeignKey(x => x.OtherListingId).OnDelete(DeleteBehavior.Restrict);
        duplicates.HasIndex(x => new { x.ListingId, x.OtherListingId }).IsUnique();
        duplicates.HasIndex(x => new { x.Status, x.CreatedAt });

        var references = model.Entity<ReferencePrice>();
        references.Property(x => x.Price).HasPrecision(14, 2);
        references.HasIndex(x => new { x.IsDemo, x.BrandKey, x.ModelKey, x.ModelYear, x.Month });
        references.HasIndex(x => new { x.IsDemo, x.Code, x.ModelYear, x.Month });

        var favorites = model.Entity<Favorite>();
        favorites.HasKey(x => new { x.UserId, x.ListingId });
        favorites.HasOne(x => x.Listing).WithMany().HasForeignKey(x => x.ListingId);
        favorites.HasOne<IdentityUser>().WithMany().HasForeignKey(x => x.UserId);

        var searches = model.Entity<SavedSearch>();
        searches.Property(x => x.FiltersJson).HasColumnType("jsonb");
        searches.Property(x => x.Name).HasMaxLength(160);
        searches.HasOne<IdentityUser>().WithMany().HasForeignKey(x => x.UserId);
        searches.HasIndex(x => new { x.UserId, x.CreatedAt });

        var alerts = model.Entity<Alert>();
        alerts.Property(x => x.EventKey).HasMaxLength(128);
        alerts.Property(x => x.Price).HasPrecision(14, 2);
        alerts.HasOne<IdentityUser>().WithMany().HasForeignKey(x => x.UserId);
        alerts.HasOne<SavedSearch>().WithMany().HasForeignKey(x => x.SavedSearchId).OnDelete(DeleteBehavior.SetNull);
        alerts.HasOne<Listing>().WithMany().HasForeignKey(x => x.ListingId);
        alerts.HasIndex(x => new { x.UserId, x.EventKey }).IsUnique();
        alerts.HasIndex(x => x.EventKey);
        alerts.HasIndex(x => new { x.UserId, x.ReadAt, x.CreatedAt });
    }

    internal Task LockCatalogAsync(CancellationToken cancellationToken) =>
        Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(159248082713024911)", cancellationToken);
}

public sealed class RadarDbContextFactory : IDesignTimeDbContextFactory<RadarDbContext>
{
    public RadarDbContext CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<RadarDbContext>()
        .UseNpgsql(Environment.GetEnvironmentVariable("ConnectionStrings__Radar") ?? "Host=localhost;Database=vehicle_radar;Username=postgres")
        .Options);
}

public static class RadarInfrastructureRegistration
{
    public static IServiceCollection AddRadarInfrastructure(this IServiceCollection services, string connectionString,
        IConfiguration? scoring = null)
    {
        services.AddDbContext<RadarDbContext>(options => options.UseNpgsql(connectionString));
        services.TryAddSingleton(TimeProvider.System);
        services.AddOptions<ScoringWeights>();
        if (scoring is not null)
            services.Configure<ScoringWeights>(scoring);
        services.AddScoped<IngestionService>();
        services.AddScoped<IReferencePriceProvider, ImportedReferencePriceProvider>();
        services.AddScoped<MarketService>();
        services.AddScoped<ReferenceService>();
        services.AddScoped<DuplicateReviewService>();
        services.AddScoped<AlertService>();
        services.AddScoped<IAlertChannel, InternalAlertChannel>();
        return services;
    }
}
