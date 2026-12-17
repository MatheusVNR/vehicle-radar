using System.Globalization;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Primitives;
using VehicleRadar.Infrastructure;

namespace VehicleRadar.Api;

public sealed class InputException(string message) : Exception(message);

internal sealed class FilterInput(IQueryCollection values)
{
    public static FilterInput FromString(string query) =>
        new(new QueryCollection(QueryHelpers.ParseQuery(query)));

    public string? Value(string key) => values[key].FirstOrDefault()?.Trim() is { Length: > 0 } s ? s : null;
    private string[] Many(string key)
    {
        var items = values[key].SelectMany(x => (x ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Distinct().ToArray();
        if (items.Length > 40 || items.Any(s => s.Length > 240)) throw new InputException("Filtro muito longo.");
        return items;
    }
    private Guid[] Ids(string key) => Many(key).Select(s => Guid.TryParse(s, out var id) ? id : throw Invalid(key)).ToArray();
    private static InputException Invalid(string key) => new($"Valor inválido no filtro {key}.");
    public int? Integer(string key, int max = int.MaxValue)
    {
        if (Value(key) is not { } raw) return null;
        return int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var i) && i <= max ? i : throw Invalid(key);
    }
    private decimal? Amount(string key)
    {
        if (Value(key) is not { } raw) return null;
        return decimal.TryParse(raw, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n) && n >= 0 ? n : throw Invalid(key);
    }
    private double? Number(string key, double min, double max)
    {
        if (Value(key) is not { } raw) return null;
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && n >= min && n <= max ? n : throw Invalid(key);
    }
    private bool Flag(string key) => Value(key) switch { null or "false" => false, "true" => true, _ => throw Invalid(key) };
    public SearchCriteria Parse()
    {
        var status = Value("availability");
        var date = Value("firstSeenAfter");
        var criteria = new SearchCriteria
        {
            Query = Value("q"), Brands = Many("make"), ExcludeBrands = Many("excludeMake"),
            Models = Many("model"), ExcludeModels = Many("excludeModel"), Versions = Many("version"), ExcludeVersions = Many("excludeVersion"),
            Engines = Many("engine"), ExcludeEngines = Many("excludeEngine"), Fuels = Many("fuel"), ExcludeFuels = Many("excludeFuel"),
            Transmissions = Many("transmission"), ExcludeTransmissions = Many("excludeTransmission"),
            Cities = Many("city"), ExcludeCities = Many("excludeCity"), States = Many("state"), ExcludeStates = Many("excludeState"),
            BodyTypes = Many("bodyType"), ExcludeBodyTypes = Many("excludeBodyType"), Colors = Many("color"), ExcludeColors = Many("excludeColor"),
            Equipment = Many("equipment"), ExcludeEquipment = Many("excludeEquipment"), SourceIds = Ids("sourceId"), ExcludeSourceIds = Ids("excludeSourceId"),
            MinYear = Integer("minYear"), MaxYear = Integer("maxYear"), MinPrice = Amount("minPrice"), MaxPrice = Amount("maxPrice"),
            MinMileage = Integer("minMileage"), MaxMileage = Integer("maxMileage"),
            Latitude = Number("lat", -90, 90), Longitude = Number("lng", -180, 180), RadiusKm = Number("radiusKm", 0, 22000),
            PriceReduction = Flag("reduced"), BelowReference = Flag("belowReference"),
            Status = status is null ? null : Enum.TryParse<AvailabilityStatus>(status, true, out var a) && Enum.IsDefined(a) ? a : throw Invalid("availability"),
            SeenSince = date is null ? null : DateTimeOffset.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var timestamp) ? timestamp.ToUniversalTime() : throw Invalid("firstSeenAfter")
        };
        if (criteria.MinYear > criteria.MaxYear || criteria.MinMileage > criteria.MaxMileage || criteria.MinPrice > criteria.MaxPrice)
            throw new InputException("O mínimo deve ser menor ou igual ao máximo.");
        if (criteria.Latitude.HasValue != criteria.Longitude.HasValue || criteria.RadiusKm.HasValue && !criteria.Latitude.HasValue)
            throw new InputException("Informe latitude e longitude para a busca por distância.");
        if (criteria.Query?.Length > 240) throw Invalid("q");
        return criteria;
    }
}
