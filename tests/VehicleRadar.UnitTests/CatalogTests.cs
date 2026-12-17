using Microsoft.EntityFrameworkCore;
using VehicleRadar.Infrastructure;
using Xunit;

namespace VehicleRadar.UnitTests;

public sealed class CatalogTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void NormalizationPreservesReportedValuesAndDoesNotSupplyMissingFacts()
    {
        var listing = Normalize(new ListingObservation
        {
            Brand = " FORD ",
            Model = "Ford New Fiesta Hatch",
            Fuel = "Gasolina/etanol",
            Transmission = "Mecânico",
            State = "Paraná",
            RawJson = """{"model":"Ford New Fiesta Hatch","power":null}"""
        });

        Assert.Equal("Ford", listing.Brand);
        Assert.Equal("Fiesta", listing.Model);
        Assert.Equal("Flex", listing.Fuel);
        Assert.Equal("Manual", listing.Transmission);
        Assert.Equal("PR", listing.State);
        Assert.Null(listing.PowerHp);
        Assert.Null(listing.ModelYear);
        Assert.Empty(listing.Version);
        Assert.Contains("Ford New Fiesta Hatch", listing.RawJson);
        Assert.Contains("catalog alias", listing.EvidenceJson);
    }

    [Fact]
    public void SearchCombinesNormalizedFacetsExclusionsDistanceAndRanges()
    {
        var listing = Normalize(new ListingObservation
        {
            Brand = "HYUNDAI",
            Model = "HB 20",
            City = "Maringá",
            State = "PR",
            Fuel = "Flex",
            ModelYear = 2018,
            Latitude = -23.4205,
            Longitude = -51.9331,
            Price = 48_000,
            Color = "Prata",
            Equipment = ["Ar-condicionado", "Direção elétrica"]
        });
        var criteria = new SearchCriteria
        {
            Query = "HB20 Maringa",
            Brands = ["Kia", "hyundai"],
            Models = ["HB 20"],
            ExcludeColors = ["Vermelho"],
            States = ["Paraná"],
            Equipment = ["ar condicionado", "direcao eletrica"],
            ExcludeEquipment = ["Teto solar"],
            MinYear = 2017,
            MaxPrice = 48_000,
            Status = AvailabilityStatus.Active,
            Latitude = -23.4436,
            Longitude = -51.873,
            RadiusKm = 8,
            SeenSince = Now.AddDays(-1)
        };
        Assert.True(criteria.Matches(listing));
        Assert.InRange(SearchCriteria.DistanceKilometers(-23.4436, -51.873).Compile()(listing)!.Value, 6, 7);
        listing.Longitude = null;
        Assert.False(criteria.Matches(listing));
        Assert.False(new SearchCriteria { Equipment = ["ar condicionado", "teto solar"] }.Matches(listing));
        Assert.False(new SearchCriteria { ExcludeEquipment = ["direção elétrica"] }.Matches(listing));
    }

    [Fact]
    public void SearchFiltersTranslateToNpgsqlSql()
    {
        using var db = new RadarDbContext(new DbContextOptionsBuilder<RadarDbContext>()
            .UseNpgsql("Host=localhost;Database=translation_test;Username=test").Options);
        var criteria = new SearchCriteria
        {
            Query = "Ford Maringá", Brands = ["Ford"], ExcludeCities = ["Sarandi"],
            Equipment = ["Ar-condicionado", "Bluetooth"], ExcludeEquipment = ["Teto solar"],
            SourceIds = [Guid.NewGuid()], MinYear = 2015, PriceReduction = true, BelowReference = true,
            Latitude = -23.42, Longitude = -51.93, RadiusKm = 100
        };

        var sql = criteria.Apply(db.Listings).OrderBy(SearchCriteria.DistanceKilometers(-23.42, -51.93)).ToQueryString();

        Assert.Contains("asin(", sql);
        Assert.Contains("EquipmentKeys", sql);
        Assert.Contains("ReferenceAmount", sql);
        Assert.Contains("ORDER BY", sql);
    }

    [Fact]
    public void ReferenceMatchingRejectsWrongFuelDemoProvenanceAndConflictingLatestPrices()
    {
        var listing = Comparable(48_000);
        var exact = Reference(52_000m);
        var wrongFuel = Reference(55_000m);
        wrongFuel.Fuel = "Diesel";
        var demo = Reference(60_000m);
        demo.IsDemo = true;

        Assert.Same(exact, ReferenceService.Match(listing, [wrongFuel, demo, exact]));
        Assert.Null(ReferenceService.Match(listing, [wrongFuel, demo]));
        Assert.Null(ReferenceService.Match(listing, [exact, Reference(50_000m)]));
        var older = Reference(49_000m);
        older.Month = exact.Month.AddMonths(-1);
        Assert.Same(exact, ReferenceService.Match(listing, [older, exact]));
    }

    [Fact]
    public void DuplicateReviewUsesEvidenceAndKeepsDifferentInventorySeparate()
    {
        var listing = Comparable(48_000);
        var same = Comparable(48_500);
        same.Mileage = 71_040;
        var different = Comparable(48_500);
        different.Mileage = 98_000;

        Assert.InRange(DuplicateReviewService.Compare(listing, same)!.Value.Confidence, 0.7m, 0.99m);
        Assert.Null(DuplicateReviewService.Compare(listing, different));
    }

    [Fact]
    public void MarketReportsSmallSamplesAndScoreUsesConfiguredWeights()
    {
        var listing = Comparable(48_000);
        var peers = new[] { Comparable(52_000), Comparable(54_000), Comparable(56_000) };
        var limited = MarketService.Summarize(listing, peers[..2]);
        Assert.Equal(2, limited.ComparableCount);
        Assert.Null(limited.MedianPrice);
        Assert.Empty(limited.Distribution);

        var market = MarketService.Summarize(listing, peers);
        Assert.Equal(54_000m, market.MedianPrice);
        Assert.Equal(3, market.Distribution.Sum(x => x.Count));
        var weights = new ScoringWeights { Reference = 100, Market = 0, Mileage = 0, Year = 0,
            Completeness = 0, PriceHistory = 0, Availability = 0 };
        var reference = new ReferenceComparison(60_000, -12_000, -20, new DateOnly(2026, 12, 1), "Fixture", "high", false);

        Assert.Equal(100, MarketService.ScoreOffer(listing, reference, market, Now, weights).Commercial);
        Assert.Equal(0, MarketService.ScoreOffer(listing, null, market, Now, weights).Commercial);
        Assert.Equal(0, MarketService.ScoreOffer(listing, reference, market, Now, weights,
            new SearchCriteria { MaxPrice = 47_000 }).Preference);
    }

    private static Listing Comparable(decimal price) => Normalize(new ListingObservation
    {
        Brand = "Hyundai", Model = "HB20", Version = "Comfort Plus 1.6", Engine = "1.6", ModelYear = 2018,
        Fuel = "Flex", Price = price, City = "Maringá", State = "PR", Mileage = 71_000,
        Color = "Prata", Seller = "Estoque de teste"
    });

    private static ReferencePrice Reference(decimal price) => new()
    {
        Brand = "Hyundai", BrandKey = "hyundai", Model = "HB20", ModelKey = "hb20", ModelYear = 2018,
        Version = "Comfort Plus 1.6", Fuel = "Flex", Price = price, Source = "Fixture", Month = new DateOnly(2026, 12, 1)
    };

    private static Listing Normalize(ListingObservation observation)
    {
        var listing = new Listing { Status = AvailabilityStatus.Active, FirstSeenAt = Now, LastSeenAt = Now };
        ListingNormalization.Apply(listing, observation);
        return listing;
    }
}
