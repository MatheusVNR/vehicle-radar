using Microsoft.EntityFrameworkCore;

namespace VehicleRadar.Infrastructure;

public sealed class ReferenceService(RadarDbContext db, MarketService market, AlertService alerts, TimeProvider clock)
{
    public async Task<int> ImportAsync(IReadOnlyCollection<ReferencePrice> prices, CancellationToken ct = default)
    {
        var incoming = prices.Select(Normalize).ToArray();
        if (incoming.Length == 0)
            return 0;

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.LockCatalogAsync(ct);
        var months = incoming.Select(x => x.Month).Distinct().ToArray();
        var sources = incoming.Select(SourceKey).Distinct().ToArray();
        var existing = await db.ReferencePrices.Where(x => months.Contains(x.Month)).ToListAsync(ct);
        var records = existing.Where(x => sources.Contains(SourceKey(x)))
            .GroupBy(Identity).ToDictionary(x => x.Key, x => x.First());
        foreach (var row in incoming)
        {
            var identity = Identity(row);
            if (records.TryGetValue(identity, out var match))
            {
                match.Price = row.Price;
                match.Brand = row.Brand;
                match.BrandKey = row.BrandKey;
                match.Model = row.Model;
                match.ModelKey = row.ModelKey;
                match.Version = row.Version;
                match.Fuel = row.Fuel;
            }
            else
            {
                records.Add(identity, row);
                db.ReferencePrices.Add(row);
            }
        }

        var brands = incoming.Select(x => x.BrandKey).Distinct().ToArray();
        var models = incoming.Select(x => x.ModelKey).Distinct().ToArray();
        var codes = incoming.Select(x => x.Code).Where(x => x.Length > 0).Distinct().ToArray();
        var listings = await db.Listings.Where(x => (brands.Contains(x.BrandKey) && models.Contains(x.ModelKey)) ||
                codes.Contains(x.ReferenceCode)).ToListAsync(ct);
        var previousAmounts = listings.ToDictionary(x => x.Id, x => x.ReferenceAmount);
        await market.ProjectAsync(listings, ct);
        var changedMatches = listings.Where(x => x.ReferenceAmount != previousAmounts[x.Id]).ToArray();
        await alerts.NotifyAsync(changedMatches, [], null, clock.GetUtcNow(), ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return incoming.Length;
    }

    internal static ReferencePrice? Match(Listing listing, IEnumerable<ReferencePrice> records)
    {
        if (listing.ModelYear is not { } year)
            return null;
        var eligible = records.Where(x => x.IsDemo == listing.IsDemo && x.ModelYear == year && x.Price > 0);
        if (listing.ReferenceCode.Length > 0)
        {
            var codeMatches = eligible.Where(x => x.Code == listing.ReferenceCode && x.BrandKey == listing.BrandKey &&
                    x.ModelKey == listing.ModelKey &&
                    (listing.FuelKey.Length == 0 || listing.FuelKey == ListingNormalization.Key(x.Fuel)))
                .ToArray();
            if (codeMatches.Length > 0)
                return LatestUnambiguous(codeMatches);

            eligible = eligible.Where(x => x.Code.Length == 0);
        }
        if (listing.BrandKey.Length == 0 || listing.ModelKey.Length == 0 || listing.VersionKey.Length == 0 || listing.FuelKey.Length == 0)
            return null;

        return LatestUnambiguous(eligible.Where(x => x.BrandKey == listing.BrandKey && x.ModelKey == listing.ModelKey &&
            ListingNormalization.Key(x.Version) == listing.VersionKey && ListingNormalization.Key(x.Fuel) == listing.FuelKey).ToArray());
    }

    private static ReferencePrice? LatestUnambiguous(ReferencePrice[] exact)
    {
        if (exact.Length == 0)
            return null;
        var latestMonth = exact.Max(x => x.Month);
        var latest = exact.Where(x => x.Month == latestMonth).ToArray();
        return latest.Select(x => x.Price).Distinct().Count() == 1
            ? latest.OrderBy(x => x.Source, StringComparer.Ordinal).ThenBy(x => x.Id).First()
            : null;
    }

    private static ReferencePrice Normalize(ReferencePrice price)
    {
        var brand = ListingNormalization.Brand(price.Brand);
        var model = ListingNormalization.Model(price.Model, brand);
        var version = ListingNormalization.Text(price.Version);
        var fuel = ListingNormalization.Fuel(price.Fuel);
        var source = ListingNormalization.Text(price.Source);
        var code = ListingNormalization.ReferenceCode(price.Code);
        if (brand.Length == 0 || model.Length == 0 || source.Length == 0 || code.Length == 0 && (version.Length == 0 || fuel.Length == 0) ||
            price.ModelYear is < 1886 or > 2100 || price.Price is < 0.01m or > 100_000_000 || price.Month.Year < 1900)
        {
            throw new ArgumentException("Reference prices require a source, brand, model, period, model year, positive value and either a code or exact trim and fuel.");
        }
        return new ReferencePrice
        {
            Brand = brand,
            Model = model,
            BrandKey = ListingNormalization.Key(brand),
            ModelKey = ListingNormalization.Key(model),
            Version = version,
            Fuel = fuel,
            Code = code,
            Source = source,
            ModelYear = price.ModelYear,
            Price = Math.Round(price.Price, 2),
            Month = new DateOnly(price.Month.Year, price.Month.Month, 1),
            IsDemo = price.IsDemo
        };
    }

    private static string SourceKey(ReferencePrice price) => ListingNormalization.Key(price.Source);

    private static (bool Demo, string Source, DateOnly Month, int Year, string Code, string Brand, string Model,
        string Version, string Fuel) Identity(ReferencePrice price) =>
        (price.IsDemo, SourceKey(price), price.Month, price.ModelYear, price.Code, price.BrandKey, price.ModelKey,
            price.Code.Length > 0 ? "" : ListingNormalization.Key(price.Version),
            price.Code.Length > 0 ? "" : ListingNormalization.Key(price.Fuel));
}
