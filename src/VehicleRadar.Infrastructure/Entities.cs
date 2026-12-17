using System.Text.Json.Serialization;

namespace VehicleRadar.Infrastructure;

public enum AvailabilityStatus { Unknown, Active, Unavailable }
public enum CollectionRunStatus { Pending, Running, Succeeded, Partial, Failed }
public enum DuplicateStatus { Pending, Confirmed, Rejected }

public sealed class CollectionSource
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Provider { get; set; } = "";
    public string? Endpoint { get; set; }
    public string ConfigurationJson { get; set; } = "{}";
    public bool IsEnabled { get; set; } = true;
    public bool IsDemo { get; set; }
    public int IntervalMinutes { get; set; } = 360;
    public int TimeoutSeconds { get; set; } = 60;
    public int MaxConcurrency { get; set; } = 1;
    public int StaleAfterMinutes { get; set; } = 4320;
    public DateTimeOffset NextRunAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastSuccessfulRunAt { get; set; }
}

public sealed class CollectionRun
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SourceId { get; set; }
    public CollectionSource? Source { get; set; }
    public CollectionRunStatus Status { get; set; } = CollectionRunStatus.Pending;
    public DateTimeOffset RequestedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public string? SafeError { get; set; }
    public int ObservedCount { get; set; }
    public int NewCount { get; set; }
    public int UpdatedCount { get; set; }
    public int UnavailableCount { get; set; }
}

public sealed class Vehicle
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTimeOffset CreatedAt { get; set; }
    [JsonIgnore]
    public List<Listing> Listings { get; set; } = [];
}

public sealed class Listing
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid VehicleId { get; set; }
    [JsonIgnore]
    public Vehicle? Vehicle { get; set; }
    public Guid SourceId { get; set; }
    public CollectionSource? Source { get; set; }
    public string ExternalId { get; set; } = "";
    public string Brand { get; set; } = "";
    public string Model { get; set; } = "";
    public string Version { get; set; } = "";
    public string Engine { get; set; } = "";
    public string Fuel { get; set; } = "";
    public string Transmission { get; set; } = "";
    public string Color { get; set; } = "";
    public string BodyType { get; set; } = "";
    public string Description { get; set; } = "";
    public string City { get; set; } = "";
    public string State { get; set; } = "";
    public string Seller { get; set; } = "";
    public string OriginalUrl { get; set; } = "";
    public string ReferenceCode { get; set; } = "";
    public int? ManufactureYear { get; set; }
    public int? ModelYear { get; set; }
    public int? PowerHp { get; set; }
    public int? Mileage { get; set; }
    public decimal? Price { get; set; }
    public decimal? InitialPrice { get; set; }
    public decimal? LowestPrice { get; set; }
    public decimal? HighestPrice { get; set; }
    public decimal? PreviousPrice { get; set; }
    [JsonIgnore]
    public decimal? LastKnownPrice { get; set; }
    public int CommercialScore { get; set; }
    public Guid? ReferencePriceId { get; set; }
    public decimal? ReferenceAmount { get; set; }
    public decimal? ReferenceDifferencePercent { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public string[] Equipment { get; set; } = [];
    public string[] ImageUrls { get; set; } = [];
    public DateTimeOffset? PublishedAt { get; set; }
    public DateTimeOffset FirstSeenAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
    public DateTimeOffset AvailabilityCheckedAt { get; set; }
    public DateTimeOffset? LastPriceChangeAt { get; set; }
    public AvailabilityStatus Status { get; set; }
    public bool IsDemo { get; set; }
    [JsonIgnore]
    public string RawJson { get; set; } = "{}";
    public string EvidenceJson { get; set; } = "{}";
    [JsonIgnore]
    public string SearchText { get; set; } = "";
    [JsonIgnore]
    public string BrandKey { get; set; } = "";
    [JsonIgnore]
    public string ModelKey { get; set; } = "";
    [JsonIgnore]
    public string VersionKey { get; set; } = "";
    [JsonIgnore]
    public string EngineKey { get; set; } = "";
    [JsonIgnore]
    public string FuelKey { get; set; } = "";
    [JsonIgnore]
    public string TransmissionKey { get; set; } = "";
    [JsonIgnore]
    public string BodyTypeKey { get; set; } = "";
    [JsonIgnore]
    public string ColorKey { get; set; } = "";
    [JsonIgnore]
    public string CityKey { get; set; } = "";
    [JsonIgnore]
    public string StateKey { get; set; } = "";
    [JsonIgnore]
    public string[] EquipmentKeys { get; set; } = [];
    public List<ListingHistory> History { get; set; } = [];
}

public sealed class ListingHistory
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ListingId { get; set; }
    public Guid? RunId { get; set; }
    public DateTimeOffset ObservedAt { get; set; }
    public decimal? Price { get; set; }
    public AvailabilityStatus Status { get; set; }
    [JsonIgnore]
    public string? RawJson { get; set; }
}

public sealed class DuplicateCandidate
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ListingId { get; set; }
    public Listing? Listing { get; set; }
    public Guid OtherListingId { get; set; }
    public Listing? OtherListing { get; set; }
    public decimal Confidence { get; set; }
    public string Reason { get; set; } = "";
    public DuplicateStatus Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
}

public sealed class ReferencePrice
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Brand { get; set; } = "";
    public string Model { get; set; } = "";
    public string Version { get; set; } = "";
    public string Fuel { get; set; } = "";
    public string Code { get; set; } = "";
    public string Source { get; set; } = "";
    [JsonIgnore]
    public string BrandKey { get; set; } = "";
    [JsonIgnore]
    public string ModelKey { get; set; } = "";
    public int ModelYear { get; set; }
    public decimal Price { get; set; }
    public DateOnly Month { get; set; }
    public bool IsDemo { get; set; }
}

public sealed class Favorite
{
    public string UserId { get; set; } = "";
    public Guid ListingId { get; set; }
    public Listing? Listing { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class SavedSearch
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string UserId { get; set; } = "";
    public string Name { get; set; } = "";
    public string FiltersJson { get; set; } = "{}";
    public string QueryString { get; set; } = "";
    public bool IsInterestProfile { get; set; }
    public bool AlertsEnabled { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class Alert
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ListingId { get; set; }
    public Guid? SavedSearchId { get; set; }
    public string UserId { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Message { get; set; } = "";
    public string EventKey { get; set; } = "";
    public decimal? Price { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ReadAt { get; set; }
}
