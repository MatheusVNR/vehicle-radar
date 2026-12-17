using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace VehicleRadar.Infrastructure;

public sealed record ReferenceComparison(
    decimal Price, decimal? Difference, decimal? DifferencePercent, DateOnly Month, string Source, string Confidence, bool IsDemo);

public sealed record PriceBucket(decimal Min, decimal Max, int Count);

public sealed record MarketComparison(
    int ComparableCount, decimal? MedianPrice, decimal? MinPrice, decimal? MaxPrice, decimal? MedianMileage,
    IReadOnlyList<PriceBucket> Distribution, decimal? TrendPercent, bool IsOutlier);

public sealed record ScoreFactor(string Name, int Value, double Weight);

public sealed record Score(
    int Commercial, int? Preference, string Confidence, IReadOnlyList<string> Positives, IReadOnlyList<string> Attention,
    IReadOnlyList<ScoreFactor> Factors);

public sealed record OfferAnalysis(ReferenceComparison? Reference, MarketComparison Market, Score Score);

public sealed class ScoringWeights
{
    public double Reference { get; set; } = 24;
    public double Market { get; set; } = 24;
    public double Mileage { get; set; } = 12;
    public double Year { get; set; } = 8;
    public double Completeness { get; set; } = 12;
    public double PriceHistory { get; set; } = 8;
    public double Availability { get; set; } = 12;
}

public sealed class MarketService(RadarDbContext db, TimeProvider clock, IOptions<ScoringWeights> options)
{
    private static readonly MarketComparison EmptyMarket = new(0, null, null, null, null, [], null, false);

    public async Task<OfferAnalysis> AnalyzeAsync(Listing listing, SearchCriteria? preferences = null, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        var inventory = await CohortQuery([listing]).AsNoTracking().ToListAsync(ct);
        var references = await ReferenceQuery([listing], now).AsNoTracking().ToListAsync(ct);
        var peers = Comparables(listing, inventory);
        var trend = await TrendAsync(peers, now, ct);
        return Evaluate(listing, peers, references, now, preferences, trend).Analysis;
    }

    internal IQueryable<Listing> CohortQuery(IReadOnlyCollection<Listing> listings)
    {
        var brands = listings.Select(x => x.BrandKey).Where(x => x.Length > 0).Distinct().ToArray();
        var models = listings.Select(x => x.ModelKey).Where(x => x.Length > 0).Distinct().ToArray();
        return db.Listings.Where(x => brands.Contains(x.BrandKey) && models.Contains(x.ModelKey));
    }

    internal async Task ProjectAsync(IReadOnlyCollection<Listing> changed, CancellationToken ct)
    {
        if (changed.Count == 0)
            return;

        var now = clock.GetUtcNow();
        var former = changed.Select(x => new Listing
        {
            BrandKey = db.Entry(x).Property(y => y.BrandKey).OriginalValue,
            ModelKey = db.Entry(x).Property(y => y.ModelKey).OriginalValue
        });
        var inventory = (await CohortQuery(changed.Concat(former).ToArray()).ToListAsync(ct))
            .Concat(changed).DistinctBy(x => x.Id).ToArray();
        var references = (await ReferenceQuery(inventory, now).ToListAsync(ct))
            .Concat(db.ReferencePrices.Local).DistinctBy(x => x.Id)
            .Where(x => x.Month <= CurrentMonth(now)).ToArray();
        var peerGroups = inventory.ToLookup(x => (x.IsDemo, x.BrandKey, x.ModelKey, x.StateKey));
        var referenceGroups = references.ToLookup(x => (x.IsDemo, x.ModelYear));

        foreach (var listing in inventory)
        {
            var peers = Comparables(listing, peerGroups[(listing.IsDemo, listing.BrandKey, listing.ModelKey, listing.StateKey)]);
            var (analysis, referenceId) = Evaluate(listing, peers,
                referenceGroups[(listing.IsDemo, listing.ModelYear ?? 0)], now);
            listing.ReferencePriceId = referenceId;
            listing.ReferenceAmount = analysis.Reference?.Price;
            listing.ReferenceDifferencePercent = analysis.Reference?.DifferencePercent;
            listing.CommercialScore = analysis.Score.Commercial;
        }
    }

    private IQueryable<ReferencePrice> ReferenceQuery(IReadOnlyCollection<Listing> listings, DateTimeOffset now)
    {
        var brands = listings.Select(x => x.BrandKey).Distinct().ToArray();
        var models = listings.Select(x => x.ModelKey).Distinct().ToArray();
        var codes = listings.Select(x => x.ReferenceCode).Where(x => x.Length > 0).Distinct().ToArray();
        var years = listings.Select(x => x.ModelYear ?? 0).Distinct().ToArray();
        var month = CurrentMonth(now);
        return db.ReferencePrices.Where(x => x.Month <= month && years.Contains(x.ModelYear) &&
            ((brands.Contains(x.BrandKey) && models.Contains(x.ModelKey)) || codes.Contains(x.Code)));
    }

    private static DateOnly CurrentMonth(DateTimeOffset now) => new(now.Year, now.Month, 1);

    private (OfferAnalysis Analysis, Guid? ReferenceId) Evaluate(Listing listing, Listing[] peers,
        IEnumerable<ReferencePrice> references, DateTimeOffset now, SearchCriteria? preferences = null, decimal? trend = null)
    {
        var match = ReferenceService.Match(listing, references);
        ReferenceComparison? reference = null;
        if (match is not null)
        {
            var difference = listing.Price - match.Price;
            reference = new ReferenceComparison(match.Price, difference, Percent(difference, match.Price), match.Month, match.Source,
                "high", match.IsDemo);
        }
        var market = Summarize(listing, peers, trend);
        return (new OfferAnalysis(reference, market, ScoreOffer(listing, reference, market, now, options.Value, preferences)), match?.Id);
    }

    private static Listing[] Comparables(Listing subject, IEnumerable<Listing> inventory)
    {
        if (subject.BrandKey.Length == 0 || subject.ModelKey.Length == 0 || subject.ModelYear is not { } year ||
            subject.VersionKey.Length == 0 || subject.EngineKey.Length == 0 || subject.StateKey.Length == 0)
            return [];

        var distance = subject.Latitude is { } lat && subject.Longitude is { } lng
            ? SearchCriteria.DistanceKilometers(lat, lng).Compile()
            : null;
        return inventory.Where(x => x.Id != subject.Id && (subject.VehicleId == Guid.Empty || x.VehicleId != subject.VehicleId) &&
                x.IsDemo == subject.IsDemo && x.Status == AvailabilityStatus.Active && x.Price is > 0 &&
                x.BrandKey == subject.BrandKey && x.ModelKey == subject.ModelKey && x.ModelYear >= year - 1 && x.ModelYear <= year + 1 &&
                x.VersionKey == subject.VersionKey && x.EngineKey == subject.EngineKey && x.StateKey == subject.StateKey &&
                (x.FuelKey.Length == 0 || subject.FuelKey.Length == 0 || x.FuelKey == subject.FuelKey) &&
                (x.TransmissionKey.Length == 0 || subject.TransmissionKey.Length == 0 || x.TransmissionKey == subject.TransmissionKey) &&
                (distance?.Invoke(x) is { } kilometers ? kilometers <= 150 : subject.CityKey.Length > 0 && x.CityKey == subject.CityKey))
            .OrderByDescending(x => x.LastSeenAt).ThenBy(x => x.Id)
            .DistinctBy(x => x.VehicleId == Guid.Empty ? x.Id : x.VehicleId).ToArray();
    }

    internal static MarketComparison Summarize(Listing listing, Listing[] peers, decimal? trend = null)
    {
        if (peers.Length == 0)
            return EmptyMarket;

        var prices = peers.Select(x => x.Price!.Value).Order().ToArray();
        if (peers.Length < 3)
            return EmptyMarket with { ComparableCount = peers.Length, MinPrice = prices[0], MaxPrice = prices[^1] };

        var median = Median(prices);
        var mileages = peers.Where(x => x.Mileage.HasValue).Select(x => (decimal)x.Mileage!.Value).Order().ToArray();
        var outlier = false;
        if (prices.Length >= 5 && listing.Price is { } price)
        {
            var firstQuartile = Median(prices[..(prices.Length / 2)]);
            var thirdQuartile = Median(prices[((prices.Length + 1) / 2)..]);
            var allowance = Math.Max((thirdQuartile - firstQuartile) * 1.5m, median * 0.10m);
            outlier = price < firstQuartile - allowance || price > thirdQuartile + allowance;
        }
        return new MarketComparison(prices.Length, median, prices[0], prices[^1],
            mileages.Length >= 3 ? Median(mileages) : null, Distribution(prices), trend, outlier);
    }

    private static PriceBucket[] Distribution(decimal[] prices)
    {
        const int buckets = 5;
        var min = prices[0];
        var max = prices[^1];
        if (min == max)
            return [new PriceBucket(min, max, prices.Length)];

        var width = (max - min) / buckets;
        var counts = new int[buckets];
        foreach (var price in prices)
            counts[Math.Min(buckets - 1, (int)((price - min) / width))]++;

        return Enumerable.Range(0, buckets).Select(index =>
            new PriceBucket(min + width * index, min + width * (index + 1), counts[index])).ToArray();
    }

    private async Task<decimal?> TrendAsync(Listing[] peers, DateTimeOffset now, CancellationToken ct)
    {
        if (peers.Length < 3)
            return null;

        var ids = peers.Select(x => x.Id).ToArray();
        var cutoff = now.AddDays(-30);
        var earliest = now.AddDays(-90);
        var historical = await db.ListingHistory.AsNoTracking().Where(x => ids.Contains(x.ListingId) &&
                x.ObservedAt <= cutoff && x.ObservedAt >= earliest && x.Price > 0 && x.Status == AvailabilityStatus.Active)
            .GroupBy(x => x.ListingId)
            .Select(group => group.OrderByDescending(x => x.ObservedAt).First()).ToListAsync(ct);
        if (historical.Count < 3)
            return null;

        var latest = peers.ToDictionary(x => x.Id, x => x.Price!.Value);
        var changes = historical.Select(x => Percent(latest[x.ListingId] - x.Price, x.Price!.Value)!.Value).Order().ToArray();
        return Median(changes);
    }

    internal static Score ScoreOffer(Listing listing, ReferenceComparison? reference, MarketComparison market,
        DateTimeOffset now, ScoringWeights weights, SearchCriteria? preferences = null)
    {
        var positives = new List<string>();
        var attention = new List<string>();
        var marketDifference = market.MedianPrice is { } median ? Percent(listing.Price - median, median) : null;
        var referenceDifference = reference?.DifferencePercent;
        var age = listing.ModelYear is { } year ? Math.Max(0, now.Year - year) : (int?)null;
        var baselineMileage = market.MedianMileage ?? (age is { } years ? Math.Max(years, 1) * 12000m : null);
        var mileage = baselineMileage is > 0 ? Percent(listing.Mileage - baselineMileage, baselineMileage.Value) : null;
        var lastDrop = listing.PreviousPrice > 0 && listing.LastPriceChangeAt >= now.AddDays(-90)
            ? Percent(listing.Price - listing.PreviousPrice, listing.PreviousPrice!.Value) : null;
        var completeness = new[]
        {
            listing.Price.HasValue, listing.ModelYear.HasValue, listing.Mileage.HasValue, listing.PowerHp.HasValue,
            listing.VersionKey.Length > 0, listing.EngineKey.Length > 0, listing.FuelKey.Length > 0,
            listing.TransmissionKey.Length > 0, listing.CityKey.Length > 0 && listing.StateKey.Length > 0,
            listing.Seller.Length > 0, listing.Equipment.Length > 0, listing.ImageUrls.Length > 0
        }.Count(x => x);
        var recency = listing.Status == AvailabilityStatus.Active ? (now - listing.LastSeenAt).TotalDays : (double?)null;
        var factors = new[]
        {
            Factor("Preço de referência", referenceDifference is { } delta ? 70 - delta * 3 : 0, weights.Reference),
            Factor("Ofertas comparáveis", marketDifference is { } relative ? 70 - relative * 3 : 0, weights.Market),
            Factor("Quilometragem", mileage is { } distance ? 75 - distance : 0, weights.Mileage),
            Factor("Ano-modelo", age is { } ageYears ? 100 - ageYears * 4 : 0, weights.Year),
            Factor("Informações anunciadas", completeness * 100m / 12, weights.Completeness),
            Factor("Histórico de preço", lastDrop is { } reduction ? 55 - reduction * 5 : 0, weights.PriceHistory),
            Factor("Disponibilidade", recency is { } days ? 100m - (decimal)Math.Clamp(days, 0, 100) * 5 : 0, weights.Availability)
        };
        if (referenceDifference < 0)
            positives.Add("Preço anunciado abaixo da referência.");
        if (referenceDifference > 0)
            attention.Add("Preço anunciado acima da referência.");
        if (marketDifference < 0)
            positives.Add("Preço abaixo da mediana dos anúncios comparáveis.");
        if (lastDrop < 0)
            positives.Add("O preço anunciado caiu nos últimos 90 dias.");
        if (mileage > 20)
            attention.Add("Quilometragem acima da base usada na análise.");
        if (market.IsOutlier)
            attention.Add("Preço discrepante entre os anúncios comparáveis.");
        if (market.ComparableCount < 3)
            attention.Add("Há poucos anúncios comparáveis.");
        if (listing.Price is null)
            attention.Add("Preço do anúncio indisponível.");
        if (listing.Status != AvailabilityStatus.Active)
            attention.Add("Anúncio sem disponibilidade ativa confirmada.");
        if (completeness < 8)
            attention.Add("O anúncio contém informações incompletas.");

        var totalWeight = factors.Sum(x => x.Weight);
        var value = totalWeight == 0 ? 0 : (int)Math.Round(factors.Sum(x => x.Value * x.Weight) / totalWeight);
        var confidence = listing.Price.HasValue && completeness >= 8 && (reference is not null || market.ComparableCount >= 5)
            ? "high" : completeness >= 6 && listing.Price.HasValue ? "moderate" : "low";
        var preference = preferences is null ? (int?)null : preferences.Matches(listing) ? 100 : 0;
        return new Score(value, preference, confidence, positives, attention, factors);
    }

    private static ScoreFactor Factor(string name, decimal value, double weight) =>
        new(name, (int)Math.Round(Math.Clamp(value, 0, 100)), double.IsFinite(weight) && weight > 0 ? Math.Min(weight, 1000) : 0);

    internal static decimal? Percent(decimal? difference, decimal basis) =>
        basis > 0 && difference.HasValue ? Math.Round(difference.Value / basis * 100, 2) : null;

    private static decimal Median(decimal[] sorted)
    {
        var mid = sorted.Length / 2;
        return sorted.Length % 2 == 0 ? (sorted[mid - 1] + sorted[mid]) / 2 : sorted[mid];
    }
}
