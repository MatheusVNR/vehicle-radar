using System.Linq.Expressions;

namespace VehicleRadar.Infrastructure;

public sealed class SearchCriteria
{
    public string? Query { get; init; }
    public string[] Brands { get; init; } = [];
    public string[] ExcludeBrands { get; init; } = [];
    public string[] Models { get; init; } = [];
    public string[] ExcludeModels { get; init; } = [];
    public string[] Versions { get; init; } = [];
    public string[] ExcludeVersions { get; init; } = [];
    public string[] Engines { get; init; } = [];
    public string[] ExcludeEngines { get; init; } = [];
    public string[] Fuels { get; init; } = [];
    public string[] ExcludeFuels { get; init; } = [];
    public string[] Transmissions { get; init; } = [];
    public string[] ExcludeTransmissions { get; init; } = [];
    public string[] BodyTypes { get; init; } = [];
    public string[] ExcludeBodyTypes { get; init; } = [];
    public string[] Colors { get; init; } = [];
    public string[] ExcludeColors { get; init; } = [];
    public string[] Cities { get; init; } = [];
    public string[] ExcludeCities { get; init; } = [];
    public string[] States { get; init; } = [];
    public string[] ExcludeStates { get; init; } = [];
    public string[] Equipment { get; init; } = [];
    public string[] ExcludeEquipment { get; init; } = [];
    public Guid[] SourceIds { get; init; } = [];
    public Guid[] ExcludeSourceIds { get; init; } = [];
    public int? MinYear { get; init; }
    public int? MaxYear { get; init; }
    public int? MinMileage { get; init; }
    public int? MaxMileage { get; init; }
    public decimal? MinPrice { get; init; }
    public decimal? MaxPrice { get; init; }
    public DateTimeOffset? SeenSince { get; init; }
    public bool PriceReduction { get; init; }
    public bool BelowReference { get; init; }
    public AvailabilityStatus? Status { get; init; }
    public double? Latitude { get; init; }
    public double? Longitude { get; init; }
    public double? RadiusKm { get; init; }

    public IQueryable<Listing> Apply(IQueryable<Listing> listings)
    {
        listings = Facet(listings, x => x.BrandKey, Keys(Brands, ListingNormalization.Brand), Keys(ExcludeBrands, ListingNormalization.Brand));
        listings = Facet(listings, x => x.ModelKey, Keys(Models, Model), Keys(ExcludeModels, Model));
        listings = Facet(listings, x => x.VersionKey, Keys(Versions), Keys(ExcludeVersions));
        listings = Facet(listings, x => x.EngineKey, Keys(Engines), Keys(ExcludeEngines));
        listings = Facet(listings, x => x.FuelKey, Keys(Fuels, ListingNormalization.Fuel), Keys(ExcludeFuels, ListingNormalization.Fuel));
        listings = Facet(listings, x => x.TransmissionKey, Keys(Transmissions, ListingNormalization.Transmission), Keys(ExcludeTransmissions, ListingNormalization.Transmission));
        listings = Facet(listings, x => x.BodyTypeKey, Keys(BodyTypes, ListingNormalization.BodyType), Keys(ExcludeBodyTypes, ListingNormalization.BodyType));
        listings = Facet(listings, x => x.ColorKey, Keys(Colors), Keys(ExcludeColors));
        listings = Facet(listings, x => x.CityKey, Keys(Cities), Keys(ExcludeCities));
        listings = Facet(listings, x => x.StateKey, Keys(States, ListingNormalization.State), Keys(ExcludeStates, ListingNormalization.State));
        listings = Facet(listings, x => x.SourceId, SourceIds ?? [], ExcludeSourceIds ?? []);

        var requiredEquipment = Keys(Equipment);
        var excludedEquipment = Keys(ExcludeEquipment);
        if (requiredEquipment.Length > 0)
            listings = listings.Where(x => requiredEquipment.All(key => x.EquipmentKeys.Contains(key)));
        if (excludedEquipment.Length > 0)
            listings = listings.Where(x => !excludedEquipment.Any(key => x.EquipmentKeys.Contains(key)));
        foreach (var term in ListingNormalization.Key(Query).Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct())
            listings = listings.Where(x => x.SearchText.Contains(term));

        if (MinYear is { } minYear)
            listings = listings.Where(x => x.ModelYear >= minYear);
        if (MaxYear is { } maxYear)
            listings = listings.Where(x => x.ModelYear <= maxYear);
        if (MinMileage is { } minMileage)
            listings = listings.Where(x => x.Mileage >= minMileage);
        if (MaxMileage is { } maxMileage)
            listings = listings.Where(x => x.Mileage <= maxMileage);
        if (MinPrice is { } minPrice)
            listings = listings.Where(x => x.Price >= minPrice);
        if (MaxPrice is { } maxPrice)
            listings = listings.Where(x => x.Price <= maxPrice);
        if (SeenSince is { } seenSince)
        {
            var utc = seenSince.ToUniversalTime();
            listings = listings.Where(x => x.FirstSeenAt >= utc);
        }
        if (PriceReduction)
            listings = listings.Where(x => x.Price < x.PreviousPrice);
        if (BelowReference)
            listings = listings.Where(x => x.Price < x.ReferenceAmount);
        if (Status is { } status)
            listings = listings.Where(x => x.Status == status);
        if (Latitude is >= -90 and <= 90 && Longitude is >= -180 and <= 180 && RadiusKm is >= 0 and < double.PositiveInfinity)
        {
            var distance = DistanceKilometers(Latitude.Value, Longitude.Value);
            var radius = RadiusKm.Value;
            Expression<Func<double?>> bound = () => radius;
            listings = listings.Where(Expression.Lambda<Func<Listing, bool>>(
                Expression.LessThanOrEqual(distance.Body, bound.Body), distance.Parameters));
        }
        return listings;
    }

    public bool Matches(Listing listing) => Apply(new[] { listing }.AsQueryable()).Any();

    public static Expression<Func<Listing, double?>> DistanceKilometers(double latitude, double longitude)
    {
        const double radians = Math.PI / 180;
        const double diameter = 12742.0176;
        var latitudeCos = Math.Cos(latitude * radians);
        return x => x.Latitude.HasValue && x.Longitude.HasValue
            ? diameter * Math.Asin(Math.Sqrt(Math.Min(1,
                Math.Pow(Math.Sin((x.Latitude.Value - latitude) * radians / 2), 2) +
                latitudeCos * Math.Cos(x.Latitude.Value * radians) *
                Math.Pow(Math.Sin((x.Longitude.Value - longitude) * radians / 2), 2))))
            : null;
    }

    private static string Model(string value) => ListingNormalization.Model(value);

    private static string[] Keys(string[]? values, Func<string, string>? normalize = null) =>
        (values ?? []).Select(value => ListingNormalization.Key(normalize is null ? value : normalize(value)))
            .Where(value => value.Length > 0).Distinct().ToArray();

    private static IQueryable<Listing> Facet<T>(IQueryable<Listing> listings, Expression<Func<Listing, T>> key,
        T[] include, T[] exclude)
    {
        if (include.Length > 0)
            listings = listings.Where(InFacet(key, include, negate: false));
        if (exclude.Length > 0)
            listings = listings.Where(InFacet(key, exclude, negate: true));
        return listings;
    }

    private static Expression<Func<Listing, bool>> InFacet<T>(Expression<Func<Listing, T>> key, T[] values, bool negate)
    {
        Expression<Func<T[]>> captured = () => values;
        var contains = Expression.Call(typeof(Enumerable), nameof(Enumerable.Contains), [typeof(T)], captured.Body, key.Body);
        return Expression.Lambda<Func<Listing, bool>>(negate ? Expression.Not(contains) : contains, key.Parameters);
    }
}
