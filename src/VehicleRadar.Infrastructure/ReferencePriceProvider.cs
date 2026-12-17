using Microsoft.EntityFrameworkCore;

namespace VehicleRadar.Infrastructure;

public interface IReferencePriceProvider
{
    Task<IReadOnlyCollection<ReferencePrice>> FindCandidatesAsync(
        IReadOnlyCollection<Listing> listings, DateOnly month, CancellationToken cancellationToken);
}

internal sealed class ImportedReferencePriceProvider(RadarDbContext db) : IReferencePriceProvider
{
    public async Task<IReadOnlyCollection<ReferencePrice>> FindCandidatesAsync(
        IReadOnlyCollection<Listing> listings, DateOnly month, CancellationToken cancellationToken)
    {
        var brands = listings.Select(x => x.BrandKey).Distinct().ToArray();
        var models = listings.Select(x => x.ModelKey).Distinct().ToArray();
        var codes = listings.Select(x => x.ReferenceCode).Where(x => x.Length > 0).Distinct().ToArray();
        var years = listings.Select(x => x.ModelYear ?? 0).Distinct().ToArray();
        var stored = await db.ReferencePrices.Where(x => x.Month <= month && years.Contains(x.ModelYear) &&
            ((brands.Contains(x.BrandKey) && models.Contains(x.ModelKey)) || codes.Contains(x.Code)))
            .ToArrayAsync(cancellationToken);
        // Reference imports recalculate listing scores within the same transaction.
        return stored.Concat(db.ReferencePrices.Local.Where(x => x.Month <= month)).DistinctBy(x => x.Id).ToArray();
    }
}
