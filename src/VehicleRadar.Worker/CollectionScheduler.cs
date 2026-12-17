using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using VehicleRadar.Infrastructure;

namespace VehicleRadar.Worker;

internal sealed class CollectionScheduler(
    IServiceScopeFactory scopes,
    IEnumerable<IVehicleListingProvider> providers,
    IConfiguration configuration,
    TimeProvider clock,
    ILogger<CollectionScheduler> logger) : BackgroundService
{
    private static readonly Guid DemoId = Guid.Parse("deecca89-e25d-4782-84f0-bafeb66601ea");
    private const long SchedulerLockKey = 0x5261646172436f6c;
    private readonly IReadOnlyDictionary<string, IVehicleListingProvider> providerByName =
        providers.ToDictionary(provider => provider.Name, StringComparer.OrdinalIgnoreCase);
    private readonly int parallelSources = Math.Clamp(configuration.GetValue("Collection:ParallelSources", 3), 1, 8);
    private readonly TimeSpan interval = TimeSpan.FromSeconds(Math.Clamp(configuration.GetValue("Collection:PollSeconds", 2), 1, 60));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var lockConnectionString = new NpgsqlConnectionStringBuilder(configuration.GetConnectionString("Radar"))
        {
            Pooling = false,
            CommandTimeout = 5,
            KeepAlive = 15
        }.ConnectionString;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var lease = new NpgsqlConnection(lockConnectionString);
                await lease.OpenAsync(stoppingToken);
                await using var claim = new NpgsqlCommand($"SELECT pg_try_advisory_lock({SchedulerLockKey})", lease);
                if (await claim.ExecuteScalarAsync(stoppingToken) is true)
                {
                    await RunAsLeaderAsync(lease, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogWarning("Collection scheduler cycle failed ({FailureType}); retrying", exception.GetType().Name);
            }
            await Task.Delay(interval, clock, stoppingToken);
        }
    }

    private async Task RunAsLeaderAsync(NpgsqlConnection lease, CancellationToken stoppingToken)
    {
        await RecoverAndSeedAsync(stoppingToken);
        if (configuration.GetValue("Collection:EnableDemo", true))
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<RadarDbContext>();
            if (!await db.ReferencePrices.AnyAsync(price => price.IsDemo && price.Source == DemoListingProvider.ReferenceSource, stoppingToken))
            {
                await DemoListingProvider.SeedReferencePricesAsync(scope.ServiceProvider.GetRequiredService<ReferenceService>(), stoppingToken);
            }
        }
        using var leaseEnded = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var active = new Dictionary<Guid, Task>();
        var refreshAt = DateTimeOffset.MinValue;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await using (var heartbeat = new NpgsqlCommand("SELECT 1", lease))
                {
                    await heartbeat.ExecuteScalarAsync(stoppingToken);
                }
                foreach (var entry in active.Where(entry => entry.Value.IsCompleted).ToArray())
                {
                    await entry.Value;
                    active.Remove(entry.Key);
                }
                if (clock.GetUtcNow() >= refreshAt)
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<IngestionService>()
                        .RefreshStalenessAsync(clock.GetUtcNow(), stoppingToken);
                    refreshAt = clock.GetUtcNow().AddMinutes(1);
                }
                if (active.Count < parallelSources)
                {
                    var candidates = await WorkToStartAsync(active.Keys.ToArray(), parallelSources - active.Count, stoppingToken);
                    foreach (var sourceId in candidates)
                    {
                        active.Add(sourceId, RunSourceAsync(sourceId, leaseEnded.Token));
                    }
                }
                await Task.Delay(interval, clock, stoppingToken);
            }
        }
        finally
        {
            await leaseEnded.CancelAsync();
            await Task.WhenAll(active.Values);
        }
    }

    private async Task RecoverAndSeedAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RadarDbContext>();
        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var interrupted = await db.Runs.Where(run => run.Status == CollectionRunStatus.Running)
            .Select(run => run.SourceId).Distinct().ToArrayAsync(cancellationToken);
        if (interrupted.Length > 0)
        {
            await db.Runs.Where(run => run.Status == CollectionRunStatus.Running)
                .ExecuteUpdateAsync(update => update.SetProperty(run => run.Status, CollectionRunStatus.Failed)
                    .SetProperty(run => run.CompletedAt, now)
                    .SetProperty(run => run.SafeError, "Collection was interrupted by a worker restart."), cancellationToken);
            await db.Sources.Where(source => interrupted.Contains(source.Id) && source.IsEnabled)
                .ExecuteUpdateAsync(update => update.SetProperty(source => source.NextRunAt, now), cancellationToken);
            logger.LogInformation("Recovered interrupted collections for {SourceCount} sources", interrupted.Length);
        }

        if (configuration.GetValue("Collection:EnableDemo", true) &&
            !await db.Sources.AnyAsync(source => source.Id == DemoId || source.Name == "Estoque demonstrativo", cancellationToken))
        {
            db.Sources.Add(new CollectionSource
            {
                Id = DemoId,
                Name = "Estoque demonstrativo",
                Provider = DemoListingProvider.ProviderName,
                ConfigurationJson = "{}",
                IsEnabled = true,
                IsDemo = true,
                IntervalMinutes = 60,
                TimeoutSeconds = 30,
                MaxConcurrency = 1,
                NextRunAt = now,
                StaleAfterMinutes = 4320
            });
            await db.SaveChangesAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
    }

    private async Task<Guid[]> WorkToStartAsync(Guid[] active, int limit, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RadarDbContext>();
        var now = clock.GetUtcNow();
        await db.Runs.Where(run => run.Status == CollectionRunStatus.Pending &&
                db.Sources.Any(source => source.Id == run.SourceId && !source.IsEnabled))
            .ExecuteUpdateAsync(update => update.SetProperty(run => run.Status, CollectionRunStatus.Failed)
                .SetProperty(run => run.CompletedAt, now)
                .SetProperty(run => run.SafeError, "The source is disabled."), cancellationToken);

        var manual = await db.Runs.Where(run => run.Status == CollectionRunStatus.Pending && !active.Contains(run.SourceId))
            .GroupBy(run => run.SourceId)
            .OrderBy(group => group.Min(run => run.RequestedAt))
            .Select(group => group.Key).Take(limit).ToArrayAsync(cancellationToken);
        if (manual.Length == limit)
        {
            return manual;
        }
        var excluded = active.Concat(manual).ToArray();
        var scheduled = await db.Sources.Where(source => source.IsEnabled && !excluded.Contains(source.Id) &&
                source.NextRunAt <= now)
            .OrderBy(source => source.NextRunAt).ThenBy(source => source.Id)
            .Select(source => source.Id).Take(limit - manual.Length).ToArrayAsync(cancellationToken);
        return [.. manual, .. scheduled];
    }

    private async Task RunSourceAsync(Guid sourceId, CancellationToken stoppingToken)
    {
        CollectionSource? source = null;
        CollectionRun? run = null;
        var watch = Stopwatch.StartNew();
        var outcome = "failed";
        var kind = "unknown";
        try
        {
            (source, run) = await ClaimAsync(sourceId, stoppingToken);
            if (source is null || run is null)
            {
                return;
            }

            if (!providerByName.TryGetValue(source.Provider, out var provider))
            {
                throw new CollectionException("No collector is registered for the source provider.");
            }
            kind = provider.Name;
            using var activity = CollectionTelemetry.Activity.StartActivity("collection.run");
            activity?.SetTag("collection.provider", kind);
            activity?.SetTag("collection.source.id", sourceId);
            activity?.SetTag("collection.run.id", run.Id);
            using var loggingScope = logger.BeginScope(new Dictionary<string, object>
            {
                ["SourceId"] = sourceId,
                ["RunId"] = run.Id
            });
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(source.TimeoutSeconds, 5, 1800)));
            var options = CollectionOptions.Parse(source.ConfigurationJson);
            var collected = await provider.CollectAsync(new CollectionContext(source, options), timeout.Token);
            await using var scope = scopes.CreateAsyncScope();
            var ingestion = scope.ServiceProvider.GetRequiredService<IngestionService>();
            var result = await ingestion.IngestAsync(source.Id, run.Id, collected.Listings, collected.IsComplete,
                collected.ObservedAt ?? clock.GetUtcNow(), timeout.Token, succeeded: collected.Diagnostic is null,
                diagnostic: collected.Diagnostic);
            outcome = collected.Diagnostic is null ? "succeeded" : "partial";
            activity?.SetTag("collection.outcome", outcome);
            ListingMetric(result.New, kind, "new");
            ListingMetric(result.Updated, kind, "updated");
            ListingMetric(result.Unavailable, kind, "unavailable");
            logger.LogInformation(
                "Collection {Outcome} for source {SourceId}, run {RunId}: {Observed} observed, {New} new, {Updated} updated, {Unavailable} unavailable",
                outcome, sourceId, run.Id, collected.Listings.Count, result.New, result.Updated, result.Unavailable);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Leave the persisted running record for recovery if the process lost its lock or is stopping.
            outcome = "interrupted";
        }
        catch (Exception exception)
        {
            var reason = SafeFailure(exception);
            logger.LogWarning("Collection failed for source {SourceId}, run {RunId}: {SafeError}", sourceId, run?.Id, reason);
            if (run is not null)
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var db = scope.ServiceProvider.GetRequiredService<RadarDbContext>();
                    var now = clock.GetUtcNow();
                    await db.Runs.Where(item => item.Id == run.Id && item.Status == CollectionRunStatus.Running)
                        .ExecuteUpdateAsync(update => update.SetProperty(item => item.Status, CollectionRunStatus.Failed)
                            .SetProperty(item => item.SafeError, reason)
                            .SetProperty(item => item.CompletedAt, now), stoppingToken);
                }
                catch (Exception updateError)
                {
                    logger.LogWarning("Could not persist collection failure for run {RunId} ({FailureType})",
                        run.Id, updateError.GetType().Name);
                    if (!stoppingToken.IsCancellationRequested)
                    {
                        // Releasing the session lock enables recovery of this run.
                        throw;
                    }
                }
            }
        }
        finally
        {
            if (run is not null)
            {
                var tags = new TagList { { "collection.provider", kind }, { "collection.outcome", outcome } };
                CollectionTelemetry.Runs.Add(1, tags);
                CollectionTelemetry.Duration.Record(watch.Elapsed.TotalSeconds, tags);
            }
        }
    }

    private async Task<(CollectionSource?, CollectionRun?)> ClaimAsync(Guid sourceId, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RadarDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var source = await db.Sources.FromSqlInterpolated($"SELECT * FROM \"Sources\" WHERE \"Id\" = {sourceId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);
        if (source is not { IsEnabled: true } || await db.Runs.AnyAsync(item => item.SourceId == sourceId &&
                item.Status == CollectionRunStatus.Running, cancellationToken))
        {
            return (null, null);
        }
        var now = clock.GetUtcNow();
        var run = await db.Runs.Where(item => item.SourceId == sourceId && item.Status == CollectionRunStatus.Pending)
            .OrderBy(item => item.RequestedAt).ThenBy(item => item.Id).FirstOrDefaultAsync(cancellationToken);
        if (run is null)
        {
            if (source.NextRunAt > now)
            {
                return (null, null);
            }
            run = new CollectionRun { Id = Guid.NewGuid(), SourceId = source.Id, RequestedAt = now };
            db.Runs.Add(run);
        }
        run.StartedAt = now;
        run.Status = CollectionRunStatus.Running;
        source.NextRunAt = source.Provider == DemoListingProvider.ProviderName && source.LastSuccessfulRunAt is null
            ? now.AddSeconds(10)
            : now.AddMinutes(Math.Clamp(source.IntervalMinutes, 1, 43_200));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (source, run);
    }

    private static void ListingMetric(int count, string provider, string change) =>
        CollectionTelemetry.Listings.Add(count, new TagList { { "collection.provider", provider }, { "listing.change", change } });

    private static string SafeFailure(Exception error) => error switch
    {
        CollectionException => error.Message,
        OperationCanceledException => "The source exceeded its collection deadline.",
        System.Text.Json.JsonException => "The source returned malformed JSON.",
        Microsoft.VisualBasic.FileIO.MalformedLineException => "The import file has a malformed CSV header.",
        System.Text.DecoderFallbackException => "The import file is not valid UTF-8.",
        HttpRequestException => "The source request did not complete.",
        IOException => "The source stream could not be read.",
        ArgumentException => "The source fields or selectors are invalid.",
        _ => "The worker failed to process this collection."
    };
}
