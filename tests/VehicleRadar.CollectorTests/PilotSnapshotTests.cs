using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using VehicleRadar.Infrastructure;
using VehicleRadar.Worker;
using Xunit.Abstractions;

namespace VehicleRadar.CollectorTests;

public sealed class PilotSnapshotTests(ITestOutputHelper output)
{
    private const string SnapshotDirectoryVariable = "RADAR_PILOT_SNAPSHOT_DIRECTORY";
    private const string ConnectionVariable = "RADAR_PILOT_TEST_DB";
    private const string LiveVariable = "RADAR_PILOT_LIVE_CHECK";

    [SnapshotTheory]
    [Trait("Category", "PilotSnapshot")]
    [InlineData("vivare", 16)]
    [InlineData("inova", 16)]
    [InlineData("neoalves", 17)]
    public async Task PublicInventorySnapshotMatchesDisabledPilotConfiguration(string pilot, int expected)
    {
        var directory = Environment.GetEnvironmentVariable(SnapshotDirectoryVariable)!;
        var snapshot = Path.Combine(directory, $"{pilot}.html");
        using var profile = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Pilots", $"{pilot}.json")));
        var name = profile.RootElement.GetProperty("name").GetString()!;
        var endpoint = new Uri(profile.RootElement.GetProperty("endpoint").GetString()!);
        var configuration = profile.RootElement.GetProperty("configuration").GetRawText();
        var options = CollectionOptions.Parse(configuration);
        Assert.False(profile.RootElement.GetProperty("isEnabled").GetBoolean());
        Assert.False(options.InventoryIsComplete);
        Assert.Null(options.AuthorizationReference);

        var page = HtmlPageReader.Read(await File.ReadAllTextAsync(snapshot), options, endpoint);

        Assert.True(page.Recognized);
        Assert.Equal(0, page.Rejected);
        Assert.Equal(expected, page.Listings.Count);
        Assert.Equal(expected, page.Listings.Select(item => item.ExternalId).Distinct().Count());
        Assert.All(page.Listings, item =>
        {
            Assert.True(item.Price > 0);
            Assert.Equal(endpoint.Host, new Uri(item.OriginalUrl).Host);
            Assert.Empty(item.Description);
            Assert.Empty(item.ImageUrls);
        });
        output.WriteLine("{0} produced {1} observations from {2}", name, page.Listings.Count, endpoint);

        var connection = Environment.GetEnvironmentVariable(ConnectionVariable);
        if (!string.IsNullOrWhiteSpace(connection))
        {
            var modifiedAt = File.GetLastWriteTimeUtc(snapshot);
            var observedAt = new DateTimeOffset(modifiedAt.AddTicks(-(modifiedAt.Ticks % 10)));
            await CheckPersistenceAsync(connection, name, endpoint, configuration, page, observedAt);
            output.WriteLine("Persisted {0} non-demo observations in the isolated pilot database", page.Listings.Count);
        }
    }

    [LiveTheory]
    [Trait("Category", "PilotLive")]
    [InlineData("vivare")]
    [InlineData("inova")]
    [InlineData("neoalves")]
    public async Task OnePageCompatibilityCheckUsesProductionHttpTransport(string pilot)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(65));
        var file = Path.Combine(AppContext.BaseDirectory, "Pilots", $"{pilot}.json");
        var profile = JsonNode.Parse(await File.ReadAllTextAsync(file, timeout.Token))!.AsObject();
        var endpoint = new Uri(profile["endpoint"]!.GetValue<string>());
        var config = profile["configuration"]!.AsObject();
        config["authorizationReference"] = "One-time compatibility check of the public inventory and robots rules";
        config["maxPages"] = 1;
        config["inventoryIsComplete"] = false;
        config.Remove("detailSelector");
        var options = CollectionOptions.Parse(config.ToJsonString());
        var source = new CollectionSource { Provider = "html", Endpoint = endpoint.AbsoluteUri, IsEnabled = false };
        await using var services = new ServiceCollection()
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().Build()).AddSingleton(TimeProvider.System)
            .AddCollectionTransport().BuildServiceProvider();
        var provider = new HtmlListingProvider(services.GetRequiredService<IRemoteFetcher>());
        var result = await provider.CollectAsync(new CollectionContext(source, options), timeout.Token);

        Assert.False(result.IsComplete);
        Assert.NotEmpty(result.Listings);
        Assert.All(result.Listings, item =>
        {
            Assert.Equal(endpoint.Host, new Uri(item.OriginalUrl).Host);
            Assert.Empty(item.Description);
            Assert.Empty(item.ImageUrls);
        });
        output.WriteLine("Live one-page probe at {0} produced {1} observations", endpoint, result.Listings.Count);
    }

    private static async Task CheckPersistenceAsync(string connection, string name, Uri endpoint, string configuration,
        ParsedPage page, DateTimeOffset observedAt)
    {
        var database = new NpgsqlConnectionStringBuilder(connection).Database;
        Assert.StartsWith("vehicle_radar_pilot", database, StringComparison.Ordinal);
        await using var services = new ServiceCollection().AddLogging().AddRadarInfrastructure(connection).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RadarDbContext>();
        await db.Database.MigrateAsync();
        var source = new CollectionSource
        {
            Name = $"{name} (compatibility probe {Guid.NewGuid():N})",
            Provider = "html",
            Endpoint = endpoint.AbsoluteUri,
            IsEnabled = false,
            ConfigurationJson = configuration
        };
        var run = new CollectionRun
        {
            SourceId = source.Id,
            Status = CollectionRunStatus.Running,
            RequestedAt = observedAt,
            StartedAt = observedAt
        };
        db.AddRange(source, run);
        await db.SaveChangesAsync();
        var result = await scope.ServiceProvider.GetRequiredService<IngestionService>().IngestAsync(
            source.Id, run.Id, page.Listings, isComplete: false, observedAt);
        Assert.Equal(page.Listings.Count, result.New);
        Assert.Equal(0, result.Unavailable);
        var persisted = await db.Listings.AsNoTracking().Where(item => item.SourceId == source.Id).ToListAsync();
        Assert.Equal(page.Listings.Count, persisted.Count);
        Assert.All(persisted, item =>
        {
            Assert.False(item.IsDemo);
            Assert.Equal(observedAt, item.LastSeenAt);
            Assert.Equal(endpoint.Host, new Uri(item.OriginalUrl).Host);
        });
    }

    public sealed class SnapshotTheoryAttribute : TheoryAttribute
    {
        public SnapshotTheoryAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SnapshotDirectoryVariable)))
            {
                Skip = $"Set {SnapshotDirectoryVariable} to the directory with separately retrieved public inventory snapshots.";
            }
        }
    }

    public sealed class LiveTheoryAttribute : TheoryAttribute
    {
        public LiveTheoryAttribute()
        {
            if (!string.Equals(Environment.GetEnvironmentVariable(LiveVariable), "true", StringComparison.OrdinalIgnoreCase))
            {
                Skip = $"Set {LiveVariable} to true for the authorized one-page probes.";
            }
        }
    }
}
