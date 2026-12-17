using System.Text.Json;
using VehicleRadar.Infrastructure;

namespace VehicleRadar.Worker;

public interface IVehicleListingProvider
{
    string Name { get; }
    Task<CollectionResult> CollectAsync(CollectionContext context, CancellationToken cancellationToken);
}

public sealed record CollectionContext(CollectionSource Source, CollectionOptions Options);

public sealed record CollectionResult(
    IReadOnlyCollection<ListingObservation> Listings,
    bool IsComplete,
    string? Diagnostic = null,
    DateTimeOffset? ObservedAt = null);

public sealed class CollectionException(string message) : Exception(message);

public sealed class CollectionOptions
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public string? Url { get; init; }
    public string? FileName { get; init; }
    public string? AuthorizationReference { get; init; }
    public string[] AllowedHosts { get; init; } = [];
    public bool InventoryIsComplete { get; init; }
    public int MaxPages { get; init; } = 20;
    public int RequestsPerMinute { get; init; } = 10;
    public string? ItemsPath { get; init; }
    public string? NextPath { get; init; }
    public string? ItemSelector { get; init; }
    public string? NextSelector { get; init; }
    public string? NextPattern { get; init; }
    public string? EmptySelector { get; init; }
    public string? WaitSelector { get; init; }
    public string? DetailSelector { get; init; }
    public string? ApiSecretName { get; init; }
    public Dictionary<string, string> Fields { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Defaults { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> FieldPatterns { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    public static CollectionOptions Parse(string? json)
    {
        try
        {
            var options = string.IsNullOrWhiteSpace(json)
                ? new CollectionOptions()
                : JsonSerializer.Deserialize<CollectionOptions>(json, JsonOptions)
                    ?? throw new CollectionException("Source configuration must be a JSON object.");
            ValidateMap(options.Fields);
            ValidateMap(options.Defaults);
            ValidateMap(options.FieldPatterns);
            return options;
        }
        catch (JsonException)
        {
            throw new CollectionException("Source configuration must be a valid JSON object.");
        }
    }

    private static void ValidateMap(Dictionary<string, string>? values)
    {
        if (values is null || values.Count > 50 || values.Any(item => item.Value is null))
        {
            throw new CollectionException("Source fields, defaults and patterns must be objects containing strings.");
        }
    }

    public Uri GetEntryPoint(CollectionSource source)
    {
        if (string.IsNullOrWhiteSpace(AuthorizationReference))
        {
            throw new CollectionException("An authorization or usage-terms reference is required.");
        }

        if (!Uri.TryCreate(source.Endpoint ?? Url, UriKind.Absolute, out var uri))
        {
            throw new CollectionException("Source endpoint must be an absolute HTTPS URL.");
        }
        return uri;
    }
}

internal sealed record ParsedPage(
    IReadOnlyCollection<ListingObservation> Listings,
    string? Next,
    bool Recognized,
    int Rejected = 0);
