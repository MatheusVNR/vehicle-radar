using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VehicleRadar.Infrastructure;

namespace VehicleRadar.Api;

internal static class Admin
{
    internal sealed record SourceInput(string Name, string Provider, string? Endpoint, string ConfigurationJson = "{}",
        bool IsEnabled = false, bool IsDemo = false, int IntervalMinutes = 360, int TimeoutSeconds = 60, int MaxConcurrency = 1);
    internal sealed record Decision(bool Accept);
    internal sealed record ReferenceInput(string Brand, string Model, string Version, string Fuel, string Code, string Source,
        int ModelYear, decimal Price, DateOnly Month, bool IsDemo = false);

    public static void Map(WebApplication app)
    {
        var admin = app.MapGroup("/api/admin").RequireAuthorization("admin");
        admin.MapGet("/sources", async (RadarDbContext db, CancellationToken ct) =>
            await db.Sources.AsNoTracking().OrderBy(x => x.Name).ToListAsync(ct));
        admin.MapPost("/sources", (SourceInput input, RadarDbContext db, CancellationToken ct) => SaveSource(null, input, db, ct));
        admin.MapPut("/sources/{id:guid}", (Guid id, SourceInput input, RadarDbContext db, CancellationToken ct) => SaveSource(id, input, db, ct));
        admin.MapPost("/sources/{id:guid}/run", async (Guid id, RadarDbContext db, CancellationToken ct) =>
        {
            var source = await db.Sources.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (source is null) return Results.NotFound();
            if (!source.IsEnabled) throw new InputException("Ative a fonte antes de solicitar a coleta.");
            var run = new CollectionRun { SourceId = id };
            db.Runs.Add(run);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException e) when (Accounts.IsUniqueViolation(e))
            { return Results.Conflict(new { detail = "Já existe uma coleta em andamento para esta fonte." }); }
            return Results.Accepted("/api/admin/runs", new { run.Id, run.SourceId, run.Status });
        });
        admin.MapGet("/runs", async (RadarDbContext db, CancellationToken ct) => await db.Runs.AsNoTracking()
            .OrderByDescending(r => r.RequestedAt).Take(200).Select(r => new
            {
                r.Id, r.SourceId, sourceName = r.Source!.Name, r.Status, r.RequestedAt, r.StartedAt, r.CompletedAt,
                r.SafeError, r.NewCount, r.UpdatedCount, r.ObservedCount, r.UnavailableCount
            }).ToListAsync(ct));
        admin.MapGet("/duplicates", async (RadarDbContext db, CancellationToken ct) => await db.DuplicateCandidates.AsNoTracking()
            .Where(d => d.Status == DuplicateStatus.Pending).OrderByDescending(d => d.Confidence).Take(200)
            .Select(d => new { d.Id, d.ListingId, d.OtherListingId, title = d.Listing!.Brand + " " + d.Listing.Model,
                otherTitle = d.OtherListing!.Brand + " " + d.OtherListing.Model, d.Confidence, d.Reason, d.Status }).ToListAsync(ct));
        admin.MapPut("/duplicates/{id:guid}", async (Guid id, Decision input, DuplicateReviewService svc, CancellationToken ct) =>
            await svc.ReviewAsync(id, input.Accept ? DuplicateStatus.Confirmed : DuplicateStatus.Rejected, ct) is null
            ? Results.NotFound() : Results.NoContent());
        admin.MapPost("/references/import", async (ReferenceInput[] input, ReferenceService service, CancellationToken ct) =>
        {
            if (input.Length is 0 or > 5000) throw new InputException("Envie de 1 a 5.000 referências por arquivo JSON.");
            var rows = new List<ReferencePrice>(input.Length);
            foreach (var item in input)
            {
                if (item is null || item.Price is < 0.01m or > 100_000_000m || item.ModelYear is < 1886 or > 2100 ||
                    item.Month.Year < 1900 || item.Month.Day != 1 ||
                    new[] { item.Brand, item.Model, item.Version, item.Fuel, item.Source }.Any(s => string.IsNullOrWhiteSpace(s) || s.Length > 200))
                    throw new InputException("Confira marca, modelo, versão, combustível, ano, preço, origem e mês das referências.");
                rows.Add(new ReferencePrice { Brand = item.Brand, Model = item.Model, Version = item.Version, Fuel = item.Fuel,
                    Code = item.Code ?? "", Source = item.Source, ModelYear = item.ModelYear, Price = item.Price, Month = item.Month, IsDemo = item.IsDemo });
            }
            return Results.Ok(new { imported = await service.ImportAsync(rows, ct) });
        });
    }

    private static async Task<IResult> SaveSource(Guid? id, SourceInput input, RadarDbContext db, CancellationToken ct)
    {
        var name = input.Name?.Trim();
        var provider = input.Provider?.ToLowerInvariant();
        if (name is not { Length: > 0 and <= 160 } || provider is not ("demo" or "file" or "html" or "api" or "javascript"))
            throw new InputException("Informe nome e provedor válidos.");
        if (input.IntervalMinutes is < 1 or > 43200 || input.TimeoutSeconds is < 5 or > 1800 || input.MaxConcurrency is < 1 or > 8)
            throw new InputException("Confira o intervalo (1–43.200 min), timeout (5–1.800 s) e concorrência (1–8).");
        if (input.ConfigurationJson is not { Length: > 0 and <= 32000 }) throw new InputException("Configuração inválida.");
        JsonElement config;
        try { config = JsonSerializer.Deserialize<JsonElement>(input.ConfigurationJson); }
        catch (JsonException) { throw new InputException("Informe um objeto JSON válido."); }
        if (config.ValueKind != JsonValueKind.Object) throw new InputException("A configuração deve ser um objeto JSON.");
        var endpoint = string.IsNullOrWhiteSpace(input.Endpoint) ? null : input.Endpoint.Trim();
        if (provider is "html" or "api" or "javascript")
        {
            if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
                !uri.IsDefaultPort || uri.IsLoopback || uri.UserInfo.Length > 0 || uri.HostNameType != UriHostNameType.Dns || !uri.Host.Contains('.'))
                throw new InputException("Informe um endereço HTTPS público, sem credenciais.");
            if (input.IsEnabled && (!config.TryGetProperty("authorizationReference", out var terms) ||
                terms.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(terms.GetString())))
                throw new InputException("Informe a origem da autorização de acesso antes de ativar a fonte.");
        }
        var source = id.HasValue ? await db.Sources.FindAsync([id.Value], ct) : new CollectionSource();
        if (source is null) return Results.NotFound();
        var demo = provider == "demo" || input.IsDemo;
        if (id.HasValue && (source.Provider != provider || source.IsDemo != demo))
            throw new InputException("Cadastre uma nova fonte para alterar seu provedor ou sua origem demonstrativa.");
        source.Name = name;
        source.Provider = provider;
        source.ConfigurationJson = config.GetRawText();
        source.Endpoint = endpoint;
        source.IsDemo = demo;
        source.IsEnabled = input.IsEnabled;
        source.IntervalMinutes = input.IntervalMinutes;
        source.TimeoutSeconds = input.TimeoutSeconds;
        source.MaxConcurrency = input.MaxConcurrency;
        if (!id.HasValue) db.Sources.Add(source);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException e) when (Accounts.IsUniqueViolation(e))
        { return Results.Conflict(new { detail = "O nome desta fonte já está em uso." }); }
        return Results.Ok(source);
    }
}
