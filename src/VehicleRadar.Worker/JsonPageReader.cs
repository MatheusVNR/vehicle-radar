using System.Text.Json;
using VehicleRadar.Infrastructure;

namespace VehicleRadar.Worker;

internal static class JsonPageReader
{
    public static ParsedPage Read(string content, CollectionOptions options, Uri? location = null)
    {
        using var document = JsonDocument.Parse(content);
        var root = document.RootElement;
        var items = options.ItemsPath is not null
            ? ListingReader.Property(root, options.ItemsPath)
            : root.ValueKind == JsonValueKind.Array ? root : ListingReader.Property(root, "listings");
        if (items.ValueKind != JsonValueKind.Array)
        {
            return new ParsedPage([], null, false);
        }

        var observations = new List<ListingObservation>();
        var rejected = 0;
        foreach (var item in items.EnumerateArray())
        {
            if (observations.Count + rejected == 10_000)
            {
                throw new CollectionException("A page exceeded the listing limit.");
            }
            var observation = ListingReader.Read(field => ReadField(item, field, options), location);
            if (observation is null)
            {
                rejected++;
            }
            else
            {
                observations.Add(observation);
            }
        }
        var nextElement = ListingReader.Property(root, options.NextPath ?? "next");
        if (nextElement.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.String))
        {
            throw new CollectionException("The JSON feed returned an invalid pagination link.");
        }
        return new ParsedPage(observations, ListingReader.StringValue(nextElement), true, rejected);
    }

    private static string? ReadField(JsonElement item, string field, CollectionOptions options)
    {
        var path = options.Fields.GetValueOrDefault(field, field);
        var value = ListingReader.StringValue(ListingReader.Property(item, path));
        return string.IsNullOrWhiteSpace(value) ? options.Defaults.GetValueOrDefault(field) : value;
    }
}
