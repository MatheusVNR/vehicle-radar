using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using VehicleRadar.Infrastructure;
using Xunit;

namespace VehicleRadar.IntegrationTests;

public sealed class MarketplaceTests(RadarFixture fixture) : IClassFixture<RadarFixture>
{
    private static ListingObservation Hatch(decimal price) => new()
    {
        ExternalId = "hatch-1", Brand = "Hyundai", Model = "HB20", Version = "Comfort", Fuel = "Flex", ModelYear = 2018,
        Price = price, Mileage = 60200, City = "Maringá", State = "PR", Color = "Branco", Transmission = "Manual",
        Latitude = -23.42, Longitude = -51.93, Equipment = ["ABS", "Ar-condicionado"]
    };

    [Fact]
    public async Task SessionsAndOwnershipAreEnforced()
    {
        using var visitor = fixture.Browser(false);
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.GetAsync("/api/admin/runs")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await visitor.PostAsJsonAsync("/api/auth/register",
            new { email = "visitor@example.test", password = "NotUsed-9_test" })).StatusCode);
        using var first = fixture.Browser();
        using var other = fixture.Browser();
        async Task SignUp(HttpClient client, string email) => (await client.PostAsJsonAsync("/api/auth/register",
            new { email, password = "SampleAccount!27" })).EnsureSuccessStatusCode();
        await SignUp(first, "first@example.test");
        await SignUp(other, "other@example.test");
        Assert.Equal(HttpStatusCode.Forbidden, (await first.GetAsync("/api/admin/sources")).StatusCode);
        var form = new { name = "Maringá", query = "city=Maring%C3%A1&maxPrice=58000", notify = true, isInterestProfile = true };
        var saved = await (await first.PostAsJsonAsync("/api/me/searches", form)).Content.ReadFromJsonAsync<JsonElement>();
        var path = "/api/me/searches/" + saved.GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsJsonAsync(path, form)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync(path)).StatusCode);
        Assert.Equal(0, (await other.GetFromJsonAsync<JsonElement>("/api/me/searches")).GetArrayLength());
        (await first.DeleteAsync(path)).EnsureSuccessStatusCode();
        (await first.PostAsync("/api/auth/logout", null)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, (await first.GetAsync("/api/me")).StatusCode);
    }

    [Fact]
    public async Task InventoryChangesSurviveRepeatCollectionAndDriveSearchAndAlerts()
    {
        var row = Hatch(50000);
        var run = await fixture.ClaimAsync();
        var concurrent = await Task.WhenAll(fixture.IngestAsync(run, [row], true), fixture.IngestAsync(run, [row], true));
        Assert.All(concurrent, result => Assert.Equal(1, result.New));
        using var owner = fixture.Browser();
        (await owner.PostAsJsonAsync("/api/auth/register", new { email = "buyer@example.test", password = "SampleAccount!27" })).EnsureSuccessStatusCode();
        var filter = "q=hb20&make=Hyundai&excludeColor=azul&equipment=ABS&city=Maringa&minYear=2018&maxPrice=50000&lat=-23.42&lng=-51.93&radiusKm=5&sort=distance";
        var results = await owner.GetFromJsonAsync<JsonElement>("/api/listings?" + filter);
        Assert.Equal(1, results.GetProperty("total").GetInt32());
        var id = results.GetProperty("items")[0].GetProperty("id").GetGuid();
        Assert.True(results.GetProperty("items")[0].GetProperty("distanceKm").GetDouble() < 0.01);
        (await owner.PutAsync($"/api/me/favorites/{id}", null)).EnsureSuccessStatusCode();
        (await owner.PutAsync($"/api/me/favorites/{id}", null)).EnsureSuccessStatusCode();
        Assert.Single((await owner.GetFromJsonAsync<JsonElement>("/api/me/favorites")).EnumerateArray());
        (await owner.PostAsJsonAsync("/api/me/searches", new { name = "HB20", query = filter, notify = true })).EnsureSuccessStatusCode();
        await fixture.IngestAsync(await fixture.ClaimAsync(), [Hatch(47000)], true);
        await fixture.IngestAsync(await fixture.ClaimAsync(), [], false);
        var details = await owner.GetFromJsonAsync<JsonElement>($"/api/listings/{id}");
        Assert.Equal(47000, details.GetProperty("price").GetDecimal());
        Assert.Equal("Active", details.GetProperty("availability").GetString());
        Assert.Equal(2, details.GetProperty("history").GetArrayLength());
        Assert.All(details.GetProperty("analysis").GetProperty("factors").EnumerateArray(), f => Assert.True(f.TryGetProperty("name", out _)));
        var alerts = await owner.GetFromJsonAsync<JsonElement>("/api/me/alerts");
        Assert.NotEmpty(alerts.EnumerateArray());
        (await owner.PutAsync("/api/me/alerts/" + alerts[0].GetProperty("id").GetString() + "/read", null)).EnsureSuccessStatusCode();

        using var admin = fixture.Browser();
        (await admin.PostAsJsonAsync("/api/auth/login", new { email = "owner@example.test", password = fixture.AdminPassword })).EnsureSuccessStatusCode();
        (await admin.PostAsJsonAsync("/api/admin/references/import", new[] { new
        {
            brand = "Hyundai", model = "HB20", version = "Comfort", fuel = "Flex", code = "h1", source = "Tabela de teste",
            modelYear = 2018, price = 49000, month = "2025-01-01", isDemo = true
        } })).EnsureSuccessStatusCode();
        var discounts = await owner.GetFromJsonAsync<JsonElement>("/api/listings?belowReference=true&reduced=true&sort=discount");
        Assert.Equal(1, discounts.GetProperty("total").GetInt32());
        var finished = await fixture.IngestAsync(await fixture.ClaimAsync(), [], true);
        Assert.Equal(1, finished.Unavailable);
        var unavailable = await owner.GetFromJsonAsync<JsonElement>("/api/listings?availability=Unavailable");
        Assert.Equal(1, unavailable.GetProperty("total").GetInt32());
        var queued = await admin.PostAsync($"/api/admin/sources/{fixture.SourceId}/run", null);
        Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync($"/api/admin/sources/{fixture.SourceId}/run", null)).StatusCode);
    }

    [Fact]
    public async Task BadFilterAndUnknownListingReturnClientErrors()
    {
        using var guest = fixture.Browser();
        foreach (var query in new[] { "minPrice=2&maxPrice=1", "page=0", "radiusKm=50", "availability=invalid", "lat=NaN", "sourceId=abc" })
            Assert.Equal(HttpStatusCode.BadRequest, (await guest.GetAsync("/api/listings?" + query)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync("/api/listings/" + Guid.NewGuid())).StatusCode);
        (await guest.GetAsync("/openapi/v1.json")).EnsureSuccessStatusCode();
    }
}
