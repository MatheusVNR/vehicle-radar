using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace VehicleRadar.Infrastructure;

public interface IAlertChannel
{
    Task EnqueueAsync(IReadOnlyCollection<Alert> alerts, CancellationToken cancellationToken);
}

internal sealed class InternalAlertChannel(RadarDbContext db) : IAlertChannel
{
    public Task EnqueueAsync(IReadOnlyCollection<Alert> alerts, CancellationToken cancellationToken)
    {
        db.Alerts.AddRange(alerts);
        return Task.CompletedTask;
    }
}

public sealed class AlertService(RadarDbContext db, IEnumerable<IAlertChannel> channels)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    internal async Task NotifyAsync(IReadOnlyCollection<Listing> changed, IReadOnlyCollection<Listing> reductions,
        Guid? runId, DateTimeOffset observedAt, CancellationToken ct)
    {
        if (changed.Count == 0)
            return;

        var pending = new List<Alert>();
        var active = changed.Where(x => x.Status == AvailabilityStatus.Active).AsQueryable();
        if (active.Any())
        {
            var searches = await db.SavedSearches.FromSqlRaw("""SELECT * FROM "SavedSearches" WHERE "AlertsEnabled" FOR KEY SHARE""")
                .AsNoTracking().ToArrayAsync(ct);
            foreach (var search in searches)
            {
                var criteria = Read(search.FiltersJson);
                if (criteria is null)
                    continue;
                foreach (var listing in criteria.Apply(active))
                {
                    pending.Add(new Alert
                    {
                        UserId = search.UserId, ListingId = listing.Id, SavedSearchId = search.Id, Price = listing.Price,
                        Kind = "searchMatch", EventKey = $"search:{search.Id:N}:{listing.Id:N}", CreatedAt = observedAt,
                        Message = $"{listing.Brand} {listing.Model} atende aos filtros da busca “{search.Name}”."
                    });
                }
            }
        }

        if (reductions.Count > 0 && runId is { } id)
        {
            var byId = reductions.ToDictionary(x => x.Id);
            var ids = byId.Keys.ToArray();
            var watchers = await db.Favorites.AsNoTracking().Where(x => ids.Contains(x.ListingId)).ToArrayAsync(ct);
            foreach (var watcher in watchers)
            {
                var listing = byId[watcher.ListingId];
                pending.Add(new Alert
                {
                    UserId = watcher.UserId, ListingId = listing.Id, Price = listing.Price, Kind = "priceDrop",
                    EventKey = $"drop:{listing.Id:N}:{id:N}", CreatedAt = observedAt,
                    Message = $"O preço anunciado de {listing.Brand} {listing.Model} caiu."
                });
            }
        }

        if (pending.Count == 0)
            return;
        var keys = pending.Select(x => x.EventKey).Distinct().ToArray();
        var existing = await db.Alerts.AsNoTracking().Where(x => keys.Contains(x.EventKey))
            .Select(x => new { x.UserId, x.EventKey }).ToArrayAsync(ct);
        var seen = existing.Select(x => (x.UserId, x.EventKey)).ToHashSet();
        var unsent = pending.Where(x => seen.Add((x.UserId, x.EventKey))).ToArray();
        foreach (var channel in channels)
            await channel.EnqueueAsync(unsent, ct);
    }

    private static SearchCriteria? Read(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<SearchCriteria>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
