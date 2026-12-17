using Microsoft.EntityFrameworkCore;

namespace VehicleRadar.Infrastructure;

public sealed class DuplicateReviewService(RadarDbContext db, MarketService market, TimeProvider clock)
{
    internal async Task RegisterAsync(IReadOnlyCollection<Listing> changed, DateTimeOffset observedAt, CancellationToken ct)
    {
        var targets = changed.Where(x => x.Status == AvailabilityStatus.Active).ToArray();
        if (targets.Length == 0)
            return;

        var urls = targets.Select(x => x.OriginalUrl).Where(x => x.Length > 0).Distinct().ToArray();
        var brands = targets.Select(x => x.BrandKey).Distinct().ToArray();
        var models = targets.Select(x => x.ModelKey).Distinct().ToArray();
        var peers = (await db.Listings.AsNoTracking().Where(x => x.Status == AvailabilityStatus.Active &&
                (urls.Contains(x.OriginalUrl) || brands.Contains(x.BrandKey) && models.Contains(x.ModelKey))).ToListAsync(ct))
            .Concat(targets).DistinctBy(x => x.Id).ToArray();
        var byUrl = peers.ToLookup(x => x.OriginalUrl);
        var byModel = peers.ToLookup(x => (x.BrandKey, x.ModelKey, x.ModelYear, x.CityKey));
        var known = new Dictionary<(Guid First, Guid Second), DuplicateCandidate>();

        foreach (var target in targets)
        {
            var pool = byModel[(target.BrandKey, target.ModelKey, target.ModelYear, target.CityKey)]
                .Concat(target.OriginalUrl.Length > 0 ? byUrl[target.OriginalUrl] : []).DistinctBy(x => x.Id);
            foreach (var peer in pool)
            {
                if (peer.SourceId == target.SourceId || peer.VehicleId == target.VehicleId || peer.IsDemo != target.IsDemo)
                    continue;
                var pair = peer.Id.CompareTo(target.Id) < 0 ? (peer.Id, target.Id) : (target.Id, peer.Id);
                if (known.ContainsKey(pair))
                    continue;
                var overlap = Compare(target, peer);
                if (overlap is { } evidence)
                {
                    known.Add(pair, new DuplicateCandidate
                    {
                        ListingId = pair.Item1, OtherListingId = pair.Item2, Confidence = evidence.Confidence,
                        Reason = evidence.Reason, CreatedAt = observedAt
                    });
                }
            }
        }
        if (known.Count == 0)
            return;

        var ids = targets.Select(x => x.Id).ToArray();
        var previous = await db.DuplicateCandidates.Where(x => ids.Contains(x.ListingId) || ids.Contains(x.OtherListingId))
            .Select(x => new { x.ListingId, x.OtherListingId }).ToArrayAsync(ct);
        foreach (var pair in previous)
            known.Remove((pair.ListingId, pair.OtherListingId));
        db.DuplicateCandidates.AddRange(known.Values);
    }

    public async Task<DuplicateCandidate?> ReviewAsync(Guid id, DuplicateStatus status, CancellationToken ct = default)
    {
        if (status is not (DuplicateStatus.Confirmed or DuplicateStatus.Rejected))
            throw new ArgumentOutOfRangeException(nameof(status));

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.LockCatalogAsync(ct);
        var candidate = await db.DuplicateCandidates.Include(x => x.Listing).Include(x => x.OtherListing)
            .SingleOrDefaultAsync(x => x.Id == id, ct);
        if (candidate is null || candidate.Status != DuplicateStatus.Pending)
            return candidate?.Status == status ? candidate : null;

        candidate.Status = status;
        candidate.ReviewedAt = clock.GetUtcNow();
        if (status == DuplicateStatus.Confirmed && candidate.Listing!.VehicleId != candidate.OtherListing!.VehicleId)
        {
            var primaryId = candidate.Listing.VehicleId;
            var secondaryId = candidate.OtherListing.VehicleId;
            var moved = await db.Listings.Where(x => x.VehicleId == secondaryId).ToArrayAsync(ct);
            foreach (var listing in moved)
                listing.VehicleId = primaryId;
            await market.ProjectAsync(moved, ct);
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return candidate;
    }

    internal static (decimal Confidence, string Reason)? Compare(Listing first, Listing second)
    {
        if (first.OriginalUrl.Length > 0 && first.OriginalUrl == second.OriginalUrl)
            return (0.99m, "Os anúncios apontam para a mesma URL de origem.");

        if (first.ModelYear is null || first.ModelYear != second.ModelYear ||
            first.VersionKey.Length == 0 || first.VersionKey != second.VersionKey ||
            first.CityKey.Length == 0 || first.CityKey != second.CityKey ||
            first.StateKey.Length == 0 || first.StateKey != second.StateKey ||
            first.Mileage is null || second.Mileage is null || Math.Abs(first.Mileage.Value - second.Mileage.Value) > 500 ||
            first.Price is not > 0 || second.Price is not > 0 || Math.Abs(first.Price.Value - second.Price.Value) > first.Price * 0.05m)
            return null;

        var seller = ListingNormalization.Key(first.Seller);
        var sameSeller = seller.Length > 0 && seller == ListingNormalization.Key(second.Seller);
        var sameColor = first.ColorKey.Length > 0 && first.ColorKey == second.ColorKey;
        var sameText = SimilarDescription(first.Description, second.Description);
        var exactMileage = first.Mileage == second.Mileage;
        if (!sameSeller && (!sameColor || !exactMileage) && !sameText)
            return null;

        var confidence = 0.62m + (sameSeller ? 0.10m : 0) + (sameColor ? 0.06m : 0) +
            (exactMileage ? 0.09m : 0) + (sameText ? 0.08m : 0);
        var reasons = new List<string> { "versão, ano, cidade, quilometragem e preço compatíveis" };
        if (sameSeller)
            reasons.Add("mesmo vendedor informado");
        if (sameColor)
            reasons.Add("mesma cor");
        if (sameText)
            reasons.Add("descrições semelhantes");
        return (confidence, "Indícios: " + string.Join(", ", reasons) + ".");
    }

    private static bool SimilarDescription(string first, string second)
    {
        var words = ListingNormalization.Key(first).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        if (words.Count < 8)
            return false;
        var other = ListingNormalization.Key(second).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        return other.Count >= 8 && words.Intersect(other).Count() >= 0.75 * words.Union(other).Count();
    }
}
