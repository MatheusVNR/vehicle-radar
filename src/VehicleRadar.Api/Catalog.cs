using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VehicleRadar.Infrastructure;

namespace VehicleRadar.Api;

internal static class Catalog
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/api/listings", SearchAsync);
        app.MapGet("/api/listings/{id:guid}", DetailAsync);
        app.MapGet("/api/sources", async (RadarDbContext db, CancellationToken ct) =>
            await db.Sources.AsNoTracking().OrderBy(s => s.Name).Select(s => new { s.Id, s.Name, s.IsDemo }).ToListAsync(ct));
        app.MapGet("/api/summary", SummaryAsync);
    }

    internal static object Card(Listing l, double? distance = null) => new
    {
        l.Id, l.VehicleId, make = l.Brand, l.Model, l.Version, year = l.ModelYear, l.Price, l.Mileage, l.City, l.State,
        l.SourceId, sourceName = l.Source?.Name, l.IsDemo, imageUrl = l.ImageUrls.FirstOrDefault(), score = l.CommercialScore,
        availability = l.Status.ToString(), l.LastSeenAt, priceDrop = Drop(l), distanceKm = distance,
        l.Transmission, l.Fuel, referencePrice = l.ReferenceAmount, discountPercent = -l.ReferenceDifferencePercent
    };

    private static decimal? Drop(Listing l) => l.PreviousPrice > l.Price ? l.PreviousPrice - l.Price : null;
    internal static IQueryable<Listing> WithSource(RadarDbContext db) => db.Listings.AsNoTracking().Include(x => x.Source);
    // Cards exclude raw source payloads, full descriptions, complete galleries and history.
    internal static IQueryable<Listing> CardRows(this IQueryable<Listing> rows) => rows.Select(x => new Listing
    {
        Id = x.Id, VehicleId = x.VehicleId, Brand = x.Brand, Model = x.Model, Version = x.Version, ModelYear = x.ModelYear,
        Price = x.Price, PreviousPrice = x.PreviousPrice, Mileage = x.Mileage, City = x.City, State = x.State, SourceId = x.SourceId,
        Source = new CollectionSource { Name = x.Source!.Name }, IsDemo = x.IsDemo, ImageUrls = x.ImageUrls.Take(1).ToArray(),
        CommercialScore = x.CommercialScore, Status = x.Status, LastSeenAt = x.LastSeenAt, Transmission = x.Transmission,
        Fuel = x.Fuel, ReferenceAmount = x.ReferenceAmount, ReferenceDifferencePercent = x.ReferenceDifferencePercent,
        Latitude = x.Latitude, Longitude = x.Longitude
    });

    private static async Task<IResult> SearchAsync(HttpRequest request, RadarDbContext db, CancellationToken ct)
    {
        var input = new FilterInput(request.Query);
        var criteria = input.Parse();
        var page = input.Integer("page", 1_000_000) ?? 1;
        var size = input.Integer("pageSize", 100) ?? 24;
        if (page == 0 || size == 0) throw new InputException("Página e tamanho devem ser positivos.");
        var query = criteria.Apply(WithSource(db));
        var order = input.Value("sort") switch
        {
            "price" => query.OrderBy(x => x.Price == null).ThenBy(x => x.Price),
            "mileage" => query.OrderBy(x => x.Mileage == null).ThenBy(x => x.Mileage),
            "recent" => query.OrderByDescending(x => x.FirstSeenAt),
            "discount" => query.OrderBy(x => x.ReferenceDifferencePercent == null).ThenBy(x => x.ReferenceDifferencePercent),
            "reduction" => query.OrderByDescending(x => x.PreviousPrice > x.Price ? x.PreviousPrice - x.Price : 0),
            "distance" when criteria.Latitude is double lat && criteria.Longitude is double lon =>
                query.OrderBy(x => x.Latitude == null || x.Longitude == null).ThenBy(SearchCriteria.DistanceKilometers(lat, lon)),
            "distance" => throw new InputException("Informe a origem para ordenar por distância."),
            null or "score" or "relevance" => query.OrderByDescending(x => x.Status == AvailabilityStatus.Active)
                .ThenByDescending(x => x.CommercialScore).ThenByDescending(x => x.LastSeenAt),
            _ => throw new InputException("Ordenação desconhecida.")
        };
        var total = await query.CountAsync(ct);
        var rows = await order.ThenBy(x => x.Id).Skip((page - 1) * size).Take(size).CardRows().ToListAsync(ct);
        var distance = criteria.Latitude is double y && criteria.Longitude is double x
            ? SearchCriteria.DistanceKilometers(y, x).Compile() : null;
        return Results.Ok(new { items = rows.Select(row => Card(row, distance?.Invoke(row))), total, page, pageSize = size });
    }

    private static async Task<IResult> SummaryAsync(RadarDbContext db, CancellationToken ct)
    {
        var all = WithSource(db);
        var live = all.Where(x => x.Status == AvailabilityStatus.Active);
        var drops = live.Where(x => x.PreviousPrice > x.Price);
        var featured = await live.OrderByDescending(x => x.CommercialScore).ThenBy(x => x.Id).Take(6).CardRows().ToListAsync(ct);
        var recent = await drops.OrderByDescending(x => x.LastPriceChangeAt).ThenBy(x => x.Id).Take(6).CardRows().ToListAsync(ct);
        return Results.Ok(new { total = await all.CountAsync(ct), active = await live.CountAsync(ct), reductions = await drops.CountAsync(ct),
            sources = await all.Select(x => x.SourceId).Distinct().CountAsync(ct), featured = featured.Select(x => Card(x)), recentDrops = recent.Select(x => Card(x)) });
    }

    private static async Task<IResult> DetailAsync(Guid id, Guid? profileId, ClaimsPrincipal user, RadarDbContext db, MarketService market, CancellationToken ct)
    {
        var l = await WithSource(db).Include(x => x.History).AsSplitQuery().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (l is null) return Results.NotFound();
        SearchCriteria? preferences = null;
        if (profileId.HasValue)
        {
            var owner = user.FindFirstValue(ClaimTypes.NameIdentifier);
            if (owner is null) return Results.Unauthorized();
            var filter = await db.SavedSearches.Where(x => x.Id == profileId && x.UserId == owner && x.IsInterestProfile)
                .Select(x => x.FiltersJson).SingleOrDefaultAsync(ct);
            if (filter is null) return Results.NotFound();
            preferences = JsonSerializer.Deserialize<SearchCriteria>(filter);
        }
        var result = await market.AnalyzeAsync(l, preferences, ct);
        var m = result.Market;
        var similar = await WithSource(db).Where(x => x.Id != id && x.VehicleId != l.VehicleId && x.IsDemo == l.IsDemo &&
            x.BrandKey == l.BrandKey && x.ModelKey == l.ModelKey && x.Status == AvailabilityStatus.Active)
            .OrderByDescending(x => x.CommercialScore).ThenBy(x => x.Id).Take(4).CardRows().ToListAsync(ct);
        return Results.Ok(new
        {
            l.Id, l.VehicleId, make = l.Brand, l.Model, l.Version, year = l.ModelYear, l.Price, l.Mileage, l.City, l.State,
            l.SourceId, sourceName = l.Source?.Name, l.IsDemo, imageUrl = l.ImageUrls.FirstOrDefault(), score = result.Score.Commercial,
            availability = l.Status.ToString(), l.LastSeenAt, priceDrop = Drop(l), l.FirstSeenAt, l.LowestPrice, l.HighestPrice,
            l.InitialPrice, l.LastPriceChangeAt, l.ManufactureYear, l.Engine, l.Fuel, l.Transmission, l.Color, l.BodyType,
            power = l.PowerHp, images = l.ImageUrls, l.Equipment, l.Description, l.Seller, l.OriginalUrl, l.PublishedAt,
            evidence = JsonSerializer.Deserialize<JsonElement>(l.EvidenceJson),
            history = l.History.OrderBy(x => x.ObservedAt).Select(h => new { at = h.ObservedAt, h.Price, availability = h.Status.ToString() }),
            analysis = new { score = result.Score.Commercial, preferenceMatch = result.Score.Preference, result.Score.Confidence,
                result.Score.Positives, cautions = result.Score.Attention, result.Score.Factors, result.Reference,
                market = new { count = m.ComparableCount, median = m.MedianPrice, min = m.MinPrice, max = m.MaxPrice,
                    typicalMileage = m.MedianMileage, trend = m.TrendPercent, m.IsOutlier, m.Distribution } },
            similar = similar.Select(x => Card(x))
        });
    }
}
