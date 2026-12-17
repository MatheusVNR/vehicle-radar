using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using VehicleRadar.Infrastructure;

namespace VehicleRadar.Worker;

internal static class HtmlPageReader
{
    public static ParsedPage Read(string content, CollectionOptions options, Uri location)
    {
        var document = new HtmlParser().ParseDocument(content);
        var next = ReadNext(document, options);
        var explicitEmpty = options.EmptySelector is not null && document.QuerySelector(options.EmptySelector) is not null;
        return options.ItemSelector is not null
            ? ReadCards(document, options, location, next, explicitEmpty)
            : ReadStructuredData(document, options, location, next, explicitEmpty);
    }

    public static (string[] Links, string? Next, bool IsEmpty, int Rejected) ReadDetailLinks(
        string content, CollectionOptions options)
    {
        var document = new HtmlParser().ParseDocument(content);
        var candidates = document.QuerySelectorAll(options.DetailSelector!).Select(element => Attribute(element, "href")).ToArray();
        var links = candidates
            .Where(link => !string.IsNullOrWhiteSpace(link)).Cast<string>().Distinct(StringComparer.Ordinal).ToArray();
        var empty = options.EmptySelector is not null && document.QuerySelector(options.EmptySelector) is not null;
        return (links, ReadNext(document, options), empty, candidates.Count(string.IsNullOrWhiteSpace));
    }

    private static string? ReadNext(IDocument document, CollectionOptions options)
    {
        var element = document.QuerySelector(options.NextSelector ?? "a[rel~=next],link[rel~=next]");
        if (element is null)
        {
            return null;
        }
        var next = Attribute(element, "href");
        if (next is not null && options.NextPattern is not null)
        {
            next = Capture(CreateCapture(options.NextPattern), next);
        }
        return string.IsNullOrWhiteSpace(next)
            ? throw new CollectionException("The next-page link did not match the expected format.")
            : next;
    }

    private static ParsedPage ReadCards(IDocument document, CollectionOptions options, Uri location, string? next, bool explicitEmpty)
    {
        var cards = document.QuerySelectorAll(options.ItemSelector!);
        if (cards.Length > 10_000)
        {
            throw new CollectionException("A page exceeded the listing limit.");
        }
        var listings = new List<ListingObservation>(cards.Length);
        var patterns = options.FieldPatterns.ToDictionary(item => item.Key, item => CreateCapture(item.Value),
            StringComparer.OrdinalIgnoreCase);
        foreach (var card in cards)
        {
            var observation = ListingReader.Read(field => ReadCardField(card, options, patterns, field), location);
            if (observation is not null)
            {
                listings.Add(observation);
            }
        }
        return new ParsedPage(listings, next, cards.Length > 0 || explicitEmpty, cards.Length - listings.Count);
    }

    private static string? ReadCardField(IElement card, CollectionOptions options, IReadOnlyDictionary<string, Regex> patterns,
        string field)
    {
        if (!options.Fields.TryGetValue(field, out var expression))
        {
            return options.Defaults.GetValueOrDefault(field);
        }
        var separator = expression.LastIndexOf("::attr(", StringComparison.Ordinal);
        var selector = separator < 0 ? expression : expression[..separator];
        var elements = selector.Length == 0 || selector == ":scope" ? [card] : card.QuerySelectorAll(selector).ToArray();
        var attribute = separator >= 0 && expression.EndsWith(')') ? expression[(separator + 7)..^1] : null;
        var value = string.Join('|', elements.Select(element => attribute is null
            ? element.TextContent.Trim()
            : Attribute(element, attribute)).Where(value => !string.IsNullOrWhiteSpace(value)));
        var extracted = patterns.TryGetValue(field, out var pattern) ? Capture(pattern, value) : value;
        return string.IsNullOrWhiteSpace(extracted) ? options.Defaults.GetValueOrDefault(field) : extracted;
    }

    private static Regex CreateCapture(string pattern)
    {
        if (pattern.Length is 0 or > 256)
        {
            throw new CollectionException("A source capture pattern must contain between 1 and 256 characters.");
        }
        var regex = new Regex(pattern, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(100));
        if (regex.GetGroupNumbers().Length != 2 || !regex.GetGroupNumbers().Contains(1))
        {
            throw new CollectionException("A source capture pattern must contain one capture group.");
        }
        return regex;
    }

    private static string? Capture(Regex pattern, string value)
    {
        if (value.Length > 4096)
        {
            return null;
        }
        var match = pattern.Match(value);
        return match.Success ? match.Groups[1].Value.Trim() : null;
    }

    private static ParsedPage ReadStructuredData(IDocument document, CollectionOptions options, Uri location,
        string? next, bool explicitEmpty)
    {
        var listings = new List<ListingObservation>();
        var recognized = explicitEmpty;
        var rejected = 0;
        foreach (var script in document.QuerySelectorAll("script[type='application/ld+json']"))
        {
            try
            {
                using var json = JsonDocument.Parse(script.TextContent.Trim().TrimStart('\uFEFF'));
                foreach (var candidate in StructuredItems(json.RootElement))
                {
                    recognized = true;
                    if (listings.Count + rejected == 10_000)
                    {
                        throw new CollectionException("A page exceeded the listing limit.");
                    }
                    var observation = ListingReader.Read(field => StructuredField(candidate, field, options), location);
                    if (observation is null)
                    {
                        rejected++;
                    }
                    else
                    {
                        listings.Add(observation);
                    }
                }
            }
            catch (JsonException)
            {
                rejected++;
            }
        }
        return new ParsedPage(listings, next, recognized, rejected);
    }

    private static string? Attribute(IElement? element, string name) => element?.GetAttribute(name)?.Trim();

    private static IEnumerable<JsonElement> StructuredItems(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Array)
        {
            return value.EnumerateArray().SelectMany(StructuredItems);
        }
        if (value.ValueKind != JsonValueKind.Object)
        {
            return [];
        }
        var types = ListingReader.StringValue(ListingReader.Property(value, "@type"))?
            .Split('|', StringSplitOptions.TrimEntries);
        if (types?.Any(type => type is "Car" or "Vehicle" or "Motorcycle" or "BusOrCoach" ||
                type.StartsWith("https://schema.org/", StringComparison.OrdinalIgnoreCase) &&
                type.Split('/')[^1] is "Car" or "Vehicle" or "Motorcycle" or "BusOrCoach") == true)
        {
            return [value];
        }
        return new[] { "@graph", "itemListElement", "item", "mainEntity" }
            .SelectMany(property => StructuredItems(ListingReader.Property(value, property)));
    }

    private static string? StructuredField(JsonElement item, string field, CollectionOptions options)
    {
        if (options.Fields.TryGetValue(field, out var overridePath))
        {
            return ListingReader.StringValue(ListingReader.Property(item, overridePath)) ?? options.Defaults.GetValueOrDefault(field);
        }
        var paths = field switch
        {
            "externalId" => new[] { "sku", "productID", "identifier.value", "identifier" },
            "brand" => ["brand.name", "brand", "manufacturer.name", "manufacturer"],
            "model" => ["model.name", "model", "vehicleModel"],
            "version" => ["vehicleConfiguration", "vehicleSpecialUsage"],
            "modelYear" => ["vehicleModelDate", "modelDate"],
            "manufactureYear" => ["productionDate"],
            "engine" => ["vehicleEngine.engineType", "vehicleEngine.engineDisplacement.value"],
            "powerHp" => ["vehicleEngine.enginePower.value"],
            "fuel" => ["fuelType"],
            "transmission" => ["vehicleTransmission"],
            "mileage" => ["mileageFromOdometer.value"],
            "bodyType" => ["bodyType"],
            "equipment" => ["vehicleInteriorType"],
            "price" => ["offers.0.price", "offers.price", "offers.priceSpecification.price", "price"],
            "currency" => ["offers.0.priceCurrency", "offers.priceCurrency", "offers.priceSpecification.priceCurrency", "priceCurrency"],
            "imageUrls" => ["image.url", "image"],
            "originalUrl" => ["offers.0.url", "offers.url", "url", "@id"],
            "isAvailable" => ["offers.0.availability", "offers.availability"],
            "seller" => ["offers.0.seller.name", "offers.seller.name", "seller.name"],
            "city" => ["offers.availableAtOrFrom.address.addressLocality", "offers.seller.address.addressLocality"],
            "state" => ["offers.availableAtOrFrom.address.addressRegion", "offers.seller.address.addressRegion"],
            "publishedAt" => ["datePublished"],
            _ => [field]
        };
        foreach (var path in paths)
        {
            var value = ListingReader.StringValue(ListingReader.Property(item, path));
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }
        return options.Defaults.GetValueOrDefault(field);
    }
}
