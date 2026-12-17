using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace VehicleRadar.Infrastructure;

public sealed record IngestionResult(int Observed, int New, int Updated, int Unavailable);

public sealed class IngestionService(
    RadarDbContext db, MarketService market, DuplicateReviewService duplicates, AlertService alerts, TimeProvider clock)
{
    public async Task<IngestionResult> IngestAsync(Guid sourceId, Guid runId, IReadOnlyCollection<ListingObservation> observations,
        bool isComplete, DateTimeOffset observedAt, CancellationToken ct = default, bool succeeded = true, string? diagnostic = null)
    {
        observedAt = observedAt.ToUniversalTime();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.LockCatalogAsync(ct);
        var run = await db.Runs.FromSqlInterpolated($"""SELECT * FROM "Runs" WHERE "Id" = {runId} FOR UPDATE""")
            .SingleOrDefaultAsync(x => x.SourceId == sourceId, ct);
        if (run is null || run.Status is CollectionRunStatus.Failed or CollectionRunStatus.Pending)
            throw new InvalidOperationException("The collection run must be claimed by the worker before ingestion.");
        if (run.Status is CollectionRunStatus.Succeeded or CollectionRunStatus.Partial)
            return new IngestionResult(run.ObservedCount, run.NewCount, run.UpdatedCount, run.UnavailableCount);

        var source = await db.Sources.SingleAsync(x => x.Id == sourceId, ct);
        if (source.LastSuccessfulRunAt > observedAt)
            throw new InvalidOperationException("A newer inventory has already been collected for this source.");

        var input = new Dictionary<string, ListingObservation>(StringComparer.Ordinal);
        foreach (var observation in observations)
        {
            var externalId = ListingNormalization.Text(observation.ExternalId, 512);
            if (externalId.Length == 0 || (observation.IsAvailable != false &&
                (ListingNormalization.Key(observation.Brand).Length == 0 || ListingNormalization.Key(observation.Model).Length == 0)))
            {
                diagnostic ??= "The inventory included observations without a usable listing identity.";
                continue;
            }
            if (!input.TryAdd(externalId, observation))
            {
                var present = input[externalId];
                if (present.Price != observation.Price || present.IsAvailable != observation.IsAvailable ||
                    present.Brand != observation.Brand || present.Model != observation.Model)
                    diagnostic ??= "The inventory included conflicting observations for an external listing ID.";
            }
        }
        succeeded &= diagnostic is null;
        var canConfirmAbsence = succeeded && isComplete;
        var current = await db.Listings.Where(x => x.SourceId == sourceId).ToDictionaryAsync(x => x.ExternalId, ct);
        var refreshed = new List<Listing>();
        var changed = new List<Listing>();
        var reductions = new List<Listing>();
        var newCount = 0;
        var updatedCount = 0;
        var unavailableCount = 0;

        foreach (var (externalId, observation) in input)
        {
            if (observation.IsAvailable == false && !canConfirmAbsence)
                continue;
            if (!current.TryGetValue(externalId, out var listing))
            {
                if (observation.IsAvailable == false)
                    continue;

                var vehicle = new Vehicle { CreatedAt = observedAt };
                listing = new Listing
                {
                    SourceId = source.Id,
                    ExternalId = externalId,
                    Vehicle = vehicle,
                    VehicleId = vehicle.Id,
                    FirstSeenAt = observedAt,
                    IsDemo = source.IsDemo
                };
                ListingNormalization.Apply(listing, observation);
                UpdatePrice(listing, observedAt);
                listing.LastSeenAt = observedAt;
                listing.AvailabilityCheckedAt = observedAt;
                listing.Status = AvailabilityStatus.Active;
                db.Listings.Add(listing);
                refreshed.Add(listing);
                changed.Add(listing);
                RecordHistory(listing, observedAt, runId, listing.RawJson);
                newCount++;
                continue;
            }

            if (listing.AvailabilityCheckedAt > observedAt)
                continue;
            listing.AvailabilityCheckedAt = observedAt;
            if (observation.IsAvailable == false)
            {
                if (MarkUnavailable(listing, runId, observedAt, ListingNormalization.Raw(observation)))
                {
                    unavailableCount++;
                    refreshed.Add(listing);
                    changed.Add(listing);
                }
                continue;
            }

            var prior = Snapshot(listing);
            var priorKnownPrice = listing.LastKnownPrice;
            ListingNormalization.Apply(listing, observation);
            UpdatePrice(listing, observedAt);
            listing.LastSeenAt = observedAt;
            listing.Status = AvailabilityStatus.Active;
            refreshed.Add(listing);
            if (Snapshot(listing) != prior)
            {
                updatedCount++;
                RecordHistory(listing, observedAt, runId, listing.RawJson);
                changed.Add(listing);
                if (listing.Price < priorKnownPrice)
                    reductions.Add(listing);
            }
        }

        if (canConfirmAbsence)
        {
            foreach (var listing in current.Values.Where(x => !input.ContainsKey(x.ExternalId) && x.AvailabilityCheckedAt <= observedAt))
            {
                listing.AvailabilityCheckedAt = observedAt;
                if (MarkUnavailable(listing, runId, observedAt))
                {
                    unavailableCount++;
                    refreshed.Add(listing);
                    changed.Add(listing);
                }
            }
        }

        await duplicates.RegisterAsync(changed, observedAt, ct);
        await market.ProjectAsync(refreshed, ct);
        await alerts.NotifyAsync(changed, reductions, runId, observedAt, ct);

        run.Status = succeeded ? CollectionRunStatus.Succeeded : CollectionRunStatus.Partial;
        run.SafeError = diagnostic is null ? null : ListingNormalization.Text(diagnostic, 300);
        run.CompletedAt = clock.GetUtcNow();
        run.ObservedCount = input.Count;
        run.NewCount = newCount;
        run.UpdatedCount = updatedCount;
        run.UnavailableCount = unavailableCount;
        if (succeeded)
            source.LastSuccessfulRunAt = observedAt;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new IngestionResult(run.ObservedCount, newCount, updatedCount, unavailableCount);
    }

    public async Task RefreshStalenessAsync(DateTimeOffset now, CancellationToken ct = default)
    {
        now = now.ToUniversalTime();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.LockCatalogAsync(ct);
        var stale = await db.Listings.Where(x => x.Status == AvailabilityStatus.Active &&
                x.Source != null && x.LastSeenAt.AddMinutes(x.Source.StaleAfterMinutes) <= now)
            .ToArrayAsync(ct);
        foreach (var listing in stale)
        {
            listing.Status = AvailabilityStatus.Unknown;
            RecordHistory(listing, now);
        }
        await market.ProjectAsync(stale, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private static void UpdatePrice(Listing listing, DateTimeOffset observedAt)
    {
        if (listing.Price is not { } price)
            return;
        listing.InitialPrice ??= price;
        listing.LowestPrice = Math.Min(listing.LowestPrice ?? price, price);
        listing.HighestPrice = Math.Max(listing.HighestPrice ?? price, price);
        if (listing.LastKnownPrice is { } prior && prior != price)
        {
            listing.PreviousPrice = prior;
            listing.LastPriceChangeAt = observedAt;
        }
        listing.LastKnownPrice = price;
    }

    private bool MarkUnavailable(Listing listing, Guid runId, DateTimeOffset observedAt, string? rawJson = null)
    {
        if (listing.Status == AvailabilityStatus.Unavailable)
            return false;
        listing.Status = AvailabilityStatus.Unavailable;
        RecordHistory(listing, observedAt, runId, rawJson);
        return true;
    }

    private void RecordHistory(Listing listing, DateTimeOffset observedAt, Guid? runId = null, string? rawJson = null) =>
        db.ListingHistory.Add(new ListingHistory
        {
            ListingId = listing.Id, RunId = runId, ObservedAt = observedAt, Price = listing.Price, Status = listing.Status,
            RawJson = rawJson
        });

    private static string Snapshot(Listing x) => JsonSerializer.Serialize(new
    {
        x.Brand, x.Model, x.Version, x.Engine, x.Transmission, x.Fuel, x.Color, x.BodyType, x.ModelYear, x.ManufactureYear,
        x.Mileage, x.PowerHp, Price = x.Price?.ToString("F2", System.Globalization.CultureInfo.InvariantCulture),
        x.City, x.State, x.Seller, x.Description, x.OriginalUrl, x.ReferenceCode,
        x.Equipment, x.ImageUrls, x.PublishedAt, x.Latitude, x.Longitude, x.Status
    });
}
