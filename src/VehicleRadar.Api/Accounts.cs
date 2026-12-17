using System.Net.Mail;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using VehicleRadar.Infrastructure;

namespace VehicleRadar.Api;

internal static class Accounts
{
    internal sealed record Credentials(string Email, string Password);
    internal sealed record SearchInput(string Name, string Query, bool Notify = true, bool IsInterestProfile = false);

    internal static bool IsUniqueViolation(DbUpdateException e) => e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };
    private static string Owner(ClaimsPrincipal principal) => principal.FindFirstValue(ClaimTypes.NameIdentifier)!;
    private static bool ValidEmail(string? email) => email is { Length: > 2 and <= 254 } && MailAddress.TryCreate(email, out var addr) && addr.Address == email;

    public static void Map(WebApplication app)
    {
        var auth = app.MapGroup("/api/auth").RequireRateLimiting("accounts");
        auth.MapPost("/register", async (Credentials input, UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn) =>
        {
            var email = input.Email?.Trim();
            if (!ValidEmail(email) || input.Password is not { Length: >= 10 and <= 128 })
                throw new InputException("Informe e-mail válido e senha de 10 a 128 caracteres, com maiúscula, minúscula, número e símbolo.");
            var user = new IdentityUser { UserName = email, Email = email };
            var result = await users.CreateAsync(user, input.Password);
            if (!result.Succeeded) throw new InputException("Confira o e-mail e use senha com maiúscula, minúscula, número e símbolo. O e-mail deve estar disponível.");
            await signIn.SignInAsync(user, isPersistent: false);
            return Results.Ok(new { email, isAdmin = false });
        });
        auth.MapPost("/login", async (Credentials input, SignInManager<IdentityUser> signIn, UserManager<IdentityUser> users) =>
        {
            if (!ValidEmail(input.Email?.Trim()) || input.Password is not { Length: > 0 and <= 128 }) return Results.Unauthorized();
            var user = await users.FindByEmailAsync(input.Email!.Trim());
            if (user is null || !(await signIn.PasswordSignInAsync(user, input.Password, false, true)).Succeeded)
                return Results.Unauthorized();
            return Results.Ok(new { user.Email, isAdmin = await users.IsInRoleAsync(user, "Admin") });
        });
        auth.MapPost("/logout", async (SignInManager<IdentityUser> signIn) =>
        { await signIn.SignOutAsync(); return Results.NoContent(); }).RequireAuthorization();

        var me = app.MapGroup("/api/me").RequireAuthorization();
        me.MapGet("", (ClaimsPrincipal user) => new { email = user.Identity!.Name, isAdmin = user.IsInRole("Admin") });
        me.MapGet("/favorites", async (ClaimsPrincipal user, RadarDbContext db, CancellationToken ct) =>
        {
            var owner = Owner(user);
            var rows = await Catalog.WithSource(db).Where(l => db.Favorites.Any(f => f.UserId == owner && f.ListingId == l.Id))
                .OrderBy(x => x.Brand).ThenBy(x => x.Model).ThenBy(x => x.Id).CardRows().ToListAsync(ct);
            return rows.Select(x => Catalog.Card(x));
        });
        me.MapPut("/favorites/{id:guid}", async (Guid id, ClaimsPrincipal user, RadarDbContext db, CancellationToken ct) =>
        {
            if (!await db.Listings.AnyAsync(x => x.Id == id, ct)) return Results.NotFound();
            db.Favorites.Add(new Favorite { UserId = Owner(user), ListingId = id });
            try { await db.SaveChangesAsync(ct); } catch (DbUpdateException e) when (IsUniqueViolation(e)) { }
            return Results.NoContent();
        });
        me.MapDelete("/favorites/{id:guid}", async (Guid id, ClaimsPrincipal user, RadarDbContext db, CancellationToken ct) =>
        {
            var owner = Owner(user);
            await db.Favorites.Where(x => x.UserId == owner && x.ListingId == id).ExecuteDeleteAsync(ct);
            return Results.NoContent();
        });
        me.MapGet("/searches", async (ClaimsPrincipal user, RadarDbContext db, CancellationToken ct) =>
        {
            var owner = Owner(user);
            return await db.SavedSearches.Where(x => x.UserId == owner).OrderByDescending(x => x.CreatedAt)
                .Select(x => new { x.Id, x.Name, query = x.QueryString, notify = x.AlertsEnabled, x.IsInterestProfile }).ToListAsync(ct);
        });
        me.MapPost("/searches", (SearchInput input, ClaimsPrincipal user, RadarDbContext db, CancellationToken ct) =>
            SaveSearch(null, input, user, db, ct));
        me.MapPut("/searches/{id:guid}", (Guid id, SearchInput input, ClaimsPrincipal user, RadarDbContext db, CancellationToken ct) =>
            SaveSearch(id, input, user, db, ct));
        me.MapDelete("/searches/{id:guid}", async (Guid id, ClaimsPrincipal user, RadarDbContext db, CancellationToken ct) =>
        {
            var owner = Owner(user);
            return await db.SavedSearches.Where(s => s.UserId == owner && s.Id == id).ExecuteDeleteAsync(ct) == 0 ?
                Results.NotFound() : Results.NoContent();
        });
        me.MapGet("/alerts", async (ClaimsPrincipal user, RadarDbContext db, CancellationToken ct) =>
        {
            var owner = Owner(user);
            return await db.Alerts.Where(x => x.UserId == owner).OrderByDescending(x => x.CreatedAt).Take(250)
                .Select(x => new { x.Id, x.Message, x.CreatedAt, x.ListingId, x.Kind, read = x.ReadAt != null }).ToListAsync(ct);
        });
        me.MapPut("/alerts/{id:guid}/read", async (Guid id, ClaimsPrincipal user, RadarDbContext db, CancellationToken ct) =>
        {
            var owner = Owner(user);
            return await db.Alerts.Where(x => x.Id == id && x.UserId == owner)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.ReadAt, a => a.ReadAt ?? DateTimeOffset.UtcNow), ct) == 0
                ? Results.NotFound() : Results.NoContent();
        });
    }

    private static async Task<IResult> SaveSearch(Guid? id, SearchInput input, ClaimsPrincipal user, RadarDbContext db, CancellationToken ct)
    {
        var name = input.Name?.Trim();
        if (name is not { Length: > 0 and <= 120 } || input.Query is null || input.Query.Length > 4096)
            throw new InputException("Informe um nome e uma busca válida.");
        var query = input.Query.TrimStart('?');
        var criteria = FilterInput.FromString(query).Parse();
        var owner = Owner(user);
        var entity = id.HasValue ? await db.SavedSearches.SingleOrDefaultAsync(x => x.Id == id && x.UserId == owner, ct)
            : new SavedSearch { UserId = owner };
        if (entity is null) return Results.NotFound();
        entity.Name = name;
        entity.IsInterestProfile = input.IsInterestProfile;
        entity.AlertsEnabled = input.Notify;
        entity.FiltersJson = JsonSerializer.Serialize(criteria);
        entity.QueryString = query;
        if (!id.HasValue) db.SavedSearches.Add(entity);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { entity.Id, entity.Name, query, notify = entity.AlertsEnabled, entity.IsInterestProfile });
    }

    public static async Task BootstrapAsync(IServiceProvider services, IConfiguration config)
    {
        var email = config["Admin:Email"]?.Trim();
        var password = config["Admin:Password"];
        if (string.IsNullOrEmpty(email) && string.IsNullOrEmpty(password)) return;
        if (!ValidEmail(email) || string.IsNullOrEmpty(password)) throw new InvalidOperationException("Configure both Admin:Email and Admin:Password.");
        var users = services.GetRequiredService<UserManager<IdentityUser>>();
        var roles = services.GetRequiredService<RoleManager<IdentityRole>>();
        var db = services.GetRequiredService<RadarDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(201683913)");
        var existing = await users.FindByEmailAsync(email!);
        if (existing is not null)
        {
            if (!await users.IsInRoleAsync(existing, "Admin"))
                throw new InvalidOperationException("Choose a fresh bootstrap email. The requested address belongs to an existing account.");
            return;
        }
        if (!await roles.RoleExistsAsync("Admin")) Ensure(await roles.CreateAsync(new IdentityRole("Admin")));
        var admin = new IdentityUser { UserName = email, Email = email };
        Ensure(await users.CreateAsync(admin, password));
        Ensure(await users.AddToRoleAsync(admin, "Admin"));
        await tx.CommitAsync();
    }

    private static void Ensure(IdentityResult result)
    {
        if (!result.Succeeded) throw new InvalidOperationException("Administrator bootstrap failed: " +
            string.Join(", ", result.Errors.Select(e => e.Code)));
    }
}
