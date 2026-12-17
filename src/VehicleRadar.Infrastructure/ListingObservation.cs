using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VehicleRadar.Infrastructure;

public sealed class ListingObservation
{
    public string ExternalId { get; init; } = "";
    public string Brand { get; init; } = "";
    public string Model { get; init; } = "";
    public string Version { get; init; } = "";
    public string Engine { get; init; } = "";
    public string Fuel { get; init; } = "";
    public string Transmission { get; init; } = "";
    public string Color { get; init; } = "";
    public string BodyType { get; init; } = "";
    public string Description { get; init; } = "";
    public string City { get; init; } = "";
    public string State { get; init; } = "";
    public string Seller { get; init; } = "";
    public string OriginalUrl { get; init; } = "";
    public string ReferenceCode { get; init; } = "";
    public int? ManufactureYear { get; init; }
    public int? ModelYear { get; init; }
    public int? PowerHp { get; init; }
    public int? Mileage { get; init; }
    public decimal? Price { get; init; }
    public double? Latitude { get; init; }
    public double? Longitude { get; init; }
    public string[] Equipment { get; init; } = [];
    public string[] ImageUrls { get; init; } = [];
    public DateTimeOffset? PublishedAt { get; init; }
    public bool? IsAvailable { get; init; }
    [JsonIgnore]
    public string RawJson { get; init; } = "";
}

internal static class ListingNormalization
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static string Text(string? value, int limit = 200)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "";
        var clean = string.Join(' ', string.Concat(value.EnumerateRunes()
            .Where(rune => !Rune.IsControl(rune) || Rune.IsWhiteSpace(rune))
            .Select(rune => Rune.IsWhiteSpace(rune) ? " " : rune.ToString()))
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return clean.Length <= limit ? clean : clean[..(char.IsHighSurrogate(clean[limit - 1]) ? limit - 1 : limit)];
    }

    public static string Key(string? value)
    {
        var builder = new StringBuilder();
        var separator = false;
        foreach (var character in Text(value, 4096).Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark)
                continue;
            if (!char.IsLetterOrDigit(character))
            {
                separator = builder.Length > 0;
                continue;
            }
            if (separator)
                builder.Append(' ');
            builder.Append(char.ToLowerInvariant(character));
            separator = false;
        }
        return builder.ToString();
    }

    public static string Brand(string? value) => Key(value) switch
    {
        "vw" or "volkswagen" => "Volkswagen",
        "gm" or "chevrolet" => "Chevrolet",
        "ford" => "Ford",
        "fiat" => "Fiat",
        "honda" => "Honda",
        "hyundai" => "Hyundai",
        "toyota" => "Toyota",
        "renault" => "Renault",
        "peugeot" => "Peugeot",
        "citroen" => "Citroën",
        "jeep" => "Jeep",
        "nissan" => "Nissan",
        "mitsubishi" => "Mitsubishi",
        "bmw" => "BMW",
        _ => Text(value)
    };

    public static string Model(string? value, string? brand = null)
    {
        var cleaned = Text(value);
        var key = Key(cleaned);
        if (Key(Brand(brand)) is "" or "ford")
        {
            if (key is "fiesta" or "new fiesta" || key.StartsWith("fiesta ", StringComparison.Ordinal) ||
                key.StartsWith("new fiesta ", StringComparison.Ordinal) || key.StartsWith("ford fiesta", StringComparison.Ordinal) ||
                key.StartsWith("ford new fiesta", StringComparison.Ordinal))
                return "Fiesta";
        }
        return key switch
        {
            "hb20" or "hb 20" => "HB20",
            "hb20s" or "hb 20s" or "hb 20 s" or "hb20 s" => "HB20S",
            "hrv" or "hr v" => "HR-V",
            "crv" or "cr v" => "CR-V",
            "onix" => "Onix",
            "onix plus" => "Onix Plus",
            "polo" => "Polo",
            "argo" => "Argo",
            "corolla" => "Corolla",
            _ => cleaned
        };
    }

    public static string Fuel(string? value) => Key(value) switch
    {
        "flex" or "gasolina etanol" or "etanol gasolina" or "alcool gasolina" or "gasolina alcool" or "bi combustivel" or "bicombustivel" => "Flex",
        "gasolina" => "Gasolina",
        "etanol" or "alcool" => "Etanol",
        "diesel" => "Diesel",
        "eletrico" => "Elétrico",
        "hibrido" => "Híbrido",
        _ => Text(value)
    };

    public static string Transmission(string? value) => Key(value) switch
    {
        "manual" or "mecanico" or "mt" => "Manual",
        "automatico" or "automatic" or "automatic transmission" or "at" => "Automático",
        "automatizado" => "Automatizado",
        "cvt" => "CVT",
        _ => Text(value)
    };

    public static string BodyType(string? value) => Key(value) switch
    {
        "hatch" or "hatchback" => "Hatch",
        "seda" or "sedan" => "Sedã",
        "suv" => "SUV",
        "picape" or "pickup" or "pick up" => "Picape",
        "perua" or "station wagon" => "Perua",
        _ => Text(value)
    };

    public static string State(string? value) => Key(value) switch
    {
        "acre" => "AC",
        "alagoas" => "AL",
        "amapa" => "AP",
        "amazonas" => "AM",
        "bahia" => "BA",
        "ceara" => "CE",
        "distrito federal" => "DF",
        "espirito santo" => "ES",
        "goias" => "GO",
        "maranhao" => "MA",
        "mato grosso" => "MT",
        "mato grosso do sul" => "MS",
        "minas gerais" => "MG",
        "para" => "PA",
        "paraiba" => "PB",
        "parana" => "PR",
        "pernambuco" => "PE",
        "piaui" => "PI",
        "rio de janeiro" => "RJ",
        "rio grande do norte" => "RN",
        "rio grande do sul" => "RS",
        "rondonia" => "RO",
        "roraima" => "RR",
        "santa catarina" => "SC",
        "sao paulo" => "SP",
        "sergipe" => "SE",
        "tocantins" => "TO",
        _ => Text(value, 50).ToUpperInvariant()
    };

    public static string ReferenceCode(string? value) => string.Concat(Key(value).Where(char.IsLetterOrDigit));

    public static void Apply(Listing listing, ListingObservation observation)
    {
        listing.Brand = Brand(observation.Brand);
        listing.Model = Model(observation.Model, listing.Brand);
        listing.Version = Text(observation.Version);
        listing.Engine = Text(observation.Engine);
        listing.Fuel = Fuel(observation.Fuel);
        listing.Transmission = Transmission(observation.Transmission);
        listing.Color = Text(observation.Color);
        listing.BodyType = BodyType(observation.BodyType);
        listing.City = Text(observation.City);
        listing.State = State(observation.State);
        listing.Seller = Text(observation.Seller);
        listing.Description = Text(observation.Description, 4000);
        listing.OriginalUrl = Url(observation.OriginalUrl);
        listing.ReferenceCode = ReferenceCode(observation.ReferenceCode);
        listing.ManufactureYear = observation.ManufactureYear is >= 1886 and <= 2100 ? observation.ManufactureYear : null;
        listing.ModelYear = observation.ModelYear is >= 1886 and <= 2100 ? observation.ModelYear : null;
        listing.PowerHp = observation.PowerHp is > 0 and <= 5000 ? observation.PowerHp : null;
        listing.Mileage = observation.Mileage is >= 0 and <= 10_000_000 ? observation.Mileage : null;
        listing.Price = observation.Price is >= 0.01m and <= 100_000_000 ? Math.Round(observation.Price.Value, 2) : null;
        listing.Latitude = observation.Latitude is >= -90 and <= 90 ? observation.Latitude : null;
        listing.Longitude = observation.Longitude is >= -180 and <= 180 ? observation.Longitude : null;
        listing.PublishedAt = observation.PublishedAt is { } published
            ? new DateTimeOffset(published.UtcTicks - published.UtcTicks % 10, TimeSpan.Zero) : null;
        listing.Equipment = (observation.Equipment ?? []).Select(item => Text(item)).Where(item => item.Length > 0)
            .DistinctBy(Key).Take(80).ToArray();
        listing.ImageUrls = (observation.ImageUrls ?? []).Select(Url).Where(url => url.Length > 0)
            .Distinct(StringComparer.Ordinal).Take(20).ToArray();
        listing.BrandKey = Key(listing.Brand);
        listing.ModelKey = Key(listing.Model);
        listing.VersionKey = Key(listing.Version);
        listing.EngineKey = Key(listing.Engine);
        listing.FuelKey = Key(listing.Fuel);
        listing.TransmissionKey = Key(listing.Transmission);
        listing.ColorKey = Key(listing.Color);
        listing.BodyTypeKey = Key(listing.BodyType);
        listing.CityKey = Key(listing.City);
        listing.StateKey = Key(listing.State);
        listing.EquipmentKeys = listing.Equipment.Select(Key).ToArray();
        listing.SearchText = Key(string.Join(' ', new[] { listing.Brand, listing.Model, listing.Version, listing.Engine, listing.Fuel,
            listing.Transmission, listing.BodyType, listing.Color, listing.City, listing.State, listing.Seller, listing.ModelYear?.ToString(),
            observation.Brand, observation.Model, string.Join(' ', listing.Equipment), listing.Description }));
        listing.RawJson = Raw(observation);
        listing.EvidenceJson = JsonSerializer.Serialize(new
        {
            origin = listing.IsDemo ? "fixture" : "source",
            reported = new
            {
                brand = Text(observation.Brand), model = Text(observation.Model),
                version = listing.Version, fuel = Text(observation.Fuel), transmission = Text(observation.Transmission),
                bodyType = Text(observation.BodyType), state = Text(observation.State), listing.ModelYear, listing.Mileage, listing.Price
            },
            normalization = new
            {
                brand = Changed(observation.Brand, listing.Brand), model = Changed(observation.Model, listing.Model),
                fuel = Changed(observation.Fuel, listing.Fuel), transmission = Changed(observation.Transmission, listing.Transmission),
                bodyType = Changed(observation.BodyType, listing.BodyType), state = Changed(observation.State, listing.State)
            }
        }, JsonOptions);
    }

    private static object? Changed(string original, string normalized) =>
        Text(original) == normalized ? null : new { method = "catalog alias", confidence = "high" };

    private static string Url(string? value)
    {
        if (value?.Length is not (> 0 and <= 1800) || !Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("https" or "http") || string.IsNullOrEmpty(uri.Host) || uri.IsLoopback ||
            !string.IsNullOrEmpty(uri.UserInfo))
            return "";
        var normalized = new UriBuilder(uri) { Fragment = "" }.Uri.AbsoluteUri;
        return normalized.Length <= 1800 ? normalized : "";
    }

    public static string Raw(ListingObservation observation)
    {
        try
        {
            if (observation.RawJson is { Length: > 0 and <= 64_000 } json &&
                !json.Contains(@"\u0000", StringComparison.OrdinalIgnoreCase))
            {
                using var document = JsonDocument.Parse(json);
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                    return document.RootElement.GetRawText();
            }
        }
        catch (JsonException)
        {
            // A malformed observation payload must not invalidate the entire inventory.
        }
        return JsonSerializer.Serialize(observation, JsonOptions).Replace(@"\u0000", "", StringComparison.OrdinalIgnoreCase);
    }
}
