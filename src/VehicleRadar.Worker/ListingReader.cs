using System.Globalization;
using System.Text.Json;
using AngleSharp.Html.Parser;
using VehicleRadar.Infrastructure;

namespace VehicleRadar.Worker;

internal static class ListingReader
{
    private static readonly CultureInfo Brazilian = CultureInfo.GetCultureInfo("pt-BR");
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static ListingObservation? Read(Func<string, string?> field, Uri? page = null)
    {
        var originalUrl = PublicUrl(field("originalUrl"), page);
        var externalId = Text(field("externalId"), 200);
        if (externalId.Length == 0 && originalUrl.Length > 0)
        {
            externalId = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(originalUrl))).ToLowerInvariant();
        }
        var brand = Text(field("brand"));
        var model = Text(field("model"));
        var available = Availability(field("isAvailable"));
        if (externalId.Length == 0 || (available != false && (brand.Length == 0 || model.Length == 0)))
        {
            return null;
        }

        var price = Amount(field("price"));
        var currency = Text(field("currency"), 3);
        var state = Text(field("state"), 50);
        var description = Text(field("description"), 4000);
        if (description.Contains('<') && description.Contains('>'))
        {
            var document = new HtmlParser().ParseDocument(description);
            foreach (var script in document.QuerySelectorAll("script,style"))
            {
                script.Remove();
            }
            description = Text(document.Body?.TextContent, 4000);
        }

        var observation = new ListingObservation
        {
            ExternalId = externalId,
            Brand = brand,
            Model = model,
            Version = Text(field("version")),
            ManufactureYear = Integer(field("manufactureYear"), 1886, 2100),
            ModelYear = Integer(field("modelYear"), 1886, 2100),
            Engine = Text(field("engine")),
            PowerHp = Integer(field("powerHp"), 1, 5000),
            Fuel = Text(field("fuel")),
            Transmission = Text(field("transmission")),
            Mileage = Integer(field("mileage"), 0, 10_000_000),
            Color = Text(field("color")),
            BodyType = Text(field("bodyType")),
            Price = (currency.Length == 0 || currency.Equals("BRL", StringComparison.OrdinalIgnoreCase))
                && price is > 0 and <= 100_000_000 ? price : null,
            Equipment = Values(field("equipment"), 80).Select(value => Text(value)).ToArray(),
            Description = description,
            ImageUrls = Values(field("imageUrls"), 20).Select(value => PublicUrl(value, page))
                .Where(value => value.Length > 0).Distinct(StringComparer.Ordinal).ToArray(),
            City = Text(field("city")),
            State = state,
            Seller = Text(field("seller")),
            OriginalUrl = originalUrl,
            PublishedAt = DateTimeOffset.TryParse(field("publishedAt"), Brazilian,
                DateTimeStyles.AssumeUniversal, out var publishedAt) ? publishedAt.ToUniversalTime() : null,
            Latitude = Coordinate(field("latitude"), 90),
            Longitude = Coordinate(field("longitude"), 180),
            ReferenceCode = Text(field("referenceCode"), 30),
            IsAvailable = available,
            RawJson = JsonSerializer.Serialize(new
            {
                brand, model, state, description, originalUrl,
                version = Text(field("version")), fuel = Text(field("fuel")), transmission = Text(field("transmission")),
                price = Text(field("price")), mileage = Text(field("mileage")),
                manufactureYear = Text(field("manufactureYear")), modelYear = Text(field("modelYear")),
                city = Text(field("city")), seller = Text(field("seller")),
                engine = Text(field("engine")), powerHp = Text(field("powerHp")), color = Text(field("color")),
                bodyType = Text(field("bodyType")), currency, available
            }, JsonOptions)
        };
        return observation;
    }

    public static JsonElement Property(JsonElement parent, string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return parent;
        }
        foreach (var segment in path.Split('.'))
        {
            if (parent.ValueKind == JsonValueKind.Array && int.TryParse(segment, out var index) &&
                index >= 0 && index < parent.GetArrayLength())
            {
                parent = parent[index];
            }
            else if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(segment, out parent))
            {
                return default;
            }
        }
        return parent;
    }

    public static string? StringValue(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
        JsonValueKind.Array => string.Join('|', value.EnumerateArray().Select(StringValue).Where(v => v is not null)),
        _ => null
    };

    private static string Text(string? value, int maximum = 200)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "";
        }
        var trimmed = string.Concat(value.Where(character => !char.IsControl(character) || char.IsWhiteSpace(character)))
            .Trim();
        return trimmed.Length <= maximum ? trimmed : trimmed[..maximum];
    }

    private static string PublicUrl(string? value, Uri? page)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "";
        }
        var created = page is null
            ? Uri.TryCreate(value, UriKind.Absolute, out var uri)
            : Uri.TryCreate(page, value, out uri);
        if (!created || uri is null)
        {
            return "";
        }
        if (!UriPolicy.IsPublicWebUri(uri) || uri.AbsoluteUri.Length > 1800)
        {
            return "";
        }
        return new UriBuilder(uri) { Fragment = "" }.Uri.AbsoluteUri;
    }

    private static string[] Values(string? value, int max) => (value ?? "")
        .Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Take(max).ToArray();

    private static decimal? Amount(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }
        var clean = value.Replace("R$", "", StringComparison.OrdinalIgnoreCase)
            .Replace("BRL", "", StringComparison.OrdinalIgnoreCase).Trim();
        if (clean.Contains(',') || (clean.Contains('.') && clean.Length - clean.LastIndexOf('.') == 4))
        {
            return decimal.TryParse(clean, NumberStyles.Number, Brazilian, out var local) ? local : null;
        }
        return decimal.TryParse(clean, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture, out var invariant) ? invariant : null;
    }

    private static int? Integer(string? value, int min, int max)
    {
        var clean = value?.Trim().Replace(".", "", StringComparison.Ordinal);
        clean = clean?.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return int.TryParse(clean, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer)
            && integer >= min && integer <= max ? integer : null;
    }

    private static double? Coordinate(string? value, double max) =>
        double.TryParse(value?.Replace(',', '.'), CultureInfo.InvariantCulture, out var number)
        && Math.Abs(number) <= max ? number : null;

    private static bool? Availability(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "false" or "sold" or "soldout" or "outofstock" or "discontinued" or "unavailable" => false,
        "true" or "instock" or "limitedavailability" or "available" => true,
        { } text when text.EndsWith("/outofstock") || text.EndsWith("/soldout") || text.EndsWith("/discontinued") => false,
        { } text when text.EndsWith("/instock") || text.EndsWith("/limitedavailability") => true,
        _ => null
    };
}
