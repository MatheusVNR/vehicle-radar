using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using VehicleRadar.Infrastructure;
using VehicleRadar.Worker;

namespace VehicleRadar.CollectorTests;

public sealed class SchedulerTests
{
    private const string ConnectionVariable = "RADAR_WORKER_TEST_DB";

    [PostgresFact]
    [Trait("Category", "WorkerPostgres")]
    public async Task TwoSchedulersRecoverInterruptedRunsAndPersistOnlyOneDemoBaselineAndUpdate()
    {
        var connection = Environment.GetEnvironmentVariable(ConnectionVariable)!;
        Assert.StartsWith("vehicle_radar_worker", new NpgsqlConnectionStringBuilder(connection).Database, StringComparison.Ordinal);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct = deadline.Token;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Radar"] = connection,
            ["Collection:ImportDirectory"] = Path.Combine(AppContext.BaseDirectory, "Fixtures"),
            ["Collection:PollSeconds"] = "1"
        }).Build();

        await using var services = new ServiceCollection().AddLogging().AddRadarInfrastructure(connection).BuildServiceProvider();
        var scopes = services.GetRequiredService<IServiceScopeFactory>();
        var clock = services.GetRequiredService<TimeProvider>();
        var logger = services.GetRequiredService<ILogger<CollectionScheduler>>();
        var providers = new IVehicleListingProvider[] { new DemoListingProvider(clock), new FileListingProvider(configuration) };
        var now = clock.GetUtcNow();
        var source = new CollectionSource
        {
            Name = $"Synthetic scheduler import {Guid.NewGuid():N}", Provider = "file", IsDemo = true,
            NextRunAt = now.AddDays(1), ConfigurationJson = JsonSerializer.Serialize(new
            {
                fileName = "worker-inventory.csv", authorizationReference = "Synthetic worker test fixture"
            })
        };
        var oldRun = new CollectionRun
        {
            SourceId = source.Id, Status = CollectionRunStatus.Running, RequestedAt = now.AddMinutes(-5), StartedAt = now.AddMinutes(-5)
        };
        var queuedSource = new CollectionSource
        {
            Name = $"Synthetic manual import {Guid.NewGuid():N}", Provider = "file", IsDemo = true,
            NextRunAt = now.AddDays(1), ConfigurationJson = source.ConfigurationJson
        };
        var queuedRun = new CollectionRun { SourceId = queuedSource.Id, RequestedAt = now };

        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<RadarDbContext>();
            await db.Database.MigrateAsync(ct);
            db.AddRange(source, oldRun, queuedSource, queuedRun);
            await db.SaveChangesAsync(ct);
        }

        using var first = new CollectionScheduler(scopes, providers, configuration, clock, logger);
        using var second = new CollectionScheduler(scopes, providers, configuration, clock, logger);
        await first.StartAsync(ct);
        await second.StartAsync(ct);
        try
        {
            while (true)
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<RadarDbContext>();
                var demo = await db.Sources.AsNoTracking().SingleOrDefaultAsync(item => item.Provider == "demo", ct);
                var demoRuns = demo is null ? [] : await db.Runs.AsNoTracking().Where(item => item.SourceId == demo.Id)
                    .OrderBy(item => item.RequestedAt).ToArrayAsync(ct);
                var recovered = await db.Runs.AsNoTracking().Where(item => item.SourceId == source.Id).ToArrayAsync(ct);
                var manual = await db.Runs.AsNoTracking().SingleAsync(item => item.Id == queuedRun.Id, ct);
                if (demoRuns.Count(run => run.Status == CollectionRunStatus.Succeeded) >= 2 &&
                    recovered.Any(run => run.Status == CollectionRunStatus.Succeeded) && manual.Status == CollectionRunStatus.Succeeded)
                {
                    Assert.Equal(2, demoRuns.Length);
                    Assert.Equal(9, demoRuns[0].NewCount);
                    Assert.Equal(0, demoRuns[1].NewCount);
                    Assert.Equal(3, demoRuns[1].UpdatedCount);
                    Assert.Equal(0, demoRuns[1].UnavailableCount);
                    Assert.Equal(2, recovered.Length);
                    Assert.Equal(CollectionRunStatus.Failed, recovered.Single(run => run.Id == oldRun.Id).Status);
                    Assert.Equal(1, manual.NewCount);
                    var listings = await db.Listings.AsNoTracking().Where(listing => listing.SourceId == demo!.Id).ToArrayAsync(ct);
                    Assert.Equal(9, listings.Length);
                    Assert.All(listings, listing => Assert.True(listing.IsDemo));
                    var reduced = listings.Single(listing => listing.ExternalId == "demo-hb20-mga-01");
                    var history = await db.ListingHistory.Where(row => row.ListingId == reduced.Id)
                        .OrderBy(row => row.ObservedAt).Select(row => row.Price).ToArrayAsync(ct);
                    Assert.Equal(new decimal?[] { 52_900m, 47_900m }, history);
                    Assert.Equal(54_300m, reduced.ReferenceAmount);
                    Assert.Null(listings.Single(listing => listing.ExternalId == "demo-onix-sar-02").ReferenceAmount);
                    Assert.Equal(3, await db.ReferencePrices.CountAsync(price => price.IsDemo && price.Source == DemoListingProvider.ReferenceSource, ct));
                    return;
                }
                await Task.Delay(TimeSpan.FromSeconds(1), ct);
            }
        }
        finally
        {
            await Task.WhenAll(first.StopAsync(CancellationToken.None), second.StopAsync(CancellationToken.None));
        }
    }

    public sealed class PostgresFactAttribute : FactAttribute
    {
        public PostgresFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ConnectionVariable)))
            {
                Skip = $"Set {ConnectionVariable} to an isolated worker test database.";
            }
        }
    }
}
