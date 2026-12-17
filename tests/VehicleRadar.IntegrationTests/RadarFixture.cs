using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using VehicleRadar.Infrastructure;
using Xunit;

namespace VehicleRadar.IntegrationTests;

public sealed class RadarFixture : IAsyncLifetime
{
    private readonly string database = "radar_test_" + Guid.NewGuid().ToString("N");
    private readonly string maintenance = Environment.GetEnvironmentVariable("RADAR_TEST_POSTGRES")
        ?? throw new InvalidOperationException("Set RADAR_TEST_POSTGRES to an isolated PostgreSQL maintenance connection.");
    private bool created;
    public WebApplicationFactory<Program> Host { get; private set; } = null!;
    public Guid SourceId { get; private set; }
    public string AdminPassword { get; } = "Vr1!" + Guid.NewGuid().ToString("N");

    public async Task InitializeAsync()
    {
        await using var server = new NpgsqlConnection(maintenance);
        await server.OpenAsync();
        await using var create = new NpgsqlCommand("CREATE DATABASE " + database, server);
        await create.ExecuteNonQueryAsync();
        created = true;
        var connection = new NpgsqlConnectionStringBuilder(maintenance) { Database = database }.ConnectionString;
        Host = new WebApplicationFactory<Program>().WithWebHostBuilder(web =>
        {
            web.UseSetting("ConnectionStrings:Radar", connection);
            web.UseSetting("Admin:Email", "owner@example.test");
            web.UseSetting("Admin:Password", AdminPassword);
        });
        await using var scope = Host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RadarDbContext>();
        var source = new CollectionSource { Name = "Teste regional", Provider = "file", IsDemo = true };
        db.Sources.Add(source);
        await db.SaveChangesAsync();
        SourceId = source.Id;
    }

    public HttpClient Browser(bool mutationHeader = true)
    {
        var client = Host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        if (mutationHeader) client.DefaultRequestHeaders.Add("X-Radar-Request", "1");
        return client;
    }

    public async Task<Guid> ClaimAsync()
    {
        await using var scope = Host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RadarDbContext>();
        var run = new CollectionRun { SourceId = SourceId, Status = CollectionRunStatus.Running };
        db.Runs.Add(run);
        await db.SaveChangesAsync();
        return run.Id;
    }

    public async Task<IngestionResult> IngestAsync(Guid runId, ListingObservation[] rows, bool complete)
    {
        await using var scope = Host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IngestionService>()
            .IngestAsync(SourceId, runId, rows, complete, DateTimeOffset.UtcNow);
    }

    public async Task DisposeAsync()
    {
        if (Host is not null) await Host.DisposeAsync();
        if (!created) return;
        await using var server = new NpgsqlConnection(maintenance);
        await server.OpenAsync();
        // The name is generated internally for this test fixture.
        await using var drop = new NpgsqlCommand("DROP DATABASE " + database + " WITH (FORCE)", server);
        await drop.ExecuteNonQueryAsync();
    }
}
