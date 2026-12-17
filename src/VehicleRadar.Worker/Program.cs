using System.Text;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using VehicleRadar.Infrastructure;
using VehicleRadar.Worker;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
var builder = WebApplication.CreateBuilder(args);
if (string.IsNullOrWhiteSpace(builder.Configuration["urls"]))
{
    builder.WebHost.UseUrls("http://127.0.0.1:8081");
}
var connectionString = builder.Configuration.GetConnectionString("Radar")
    ?? throw new InvalidOperationException("Configure ConnectionStrings:Radar before starting the collection worker.");

builder.Services.AddRadarInfrastructure(connectionString, builder.Configuration.GetSection("Scoring"));
builder.Services.AddHealthChecks().AddCheck<WorkerDatabaseHealth>("postgresql", tags: ["ready"]);
builder.Services.AddCollectionTransport();
builder.Services.AddSingleton<IVehicleListingProvider, DemoListingProvider>();
builder.Services.AddSingleton<IVehicleListingProvider, FileListingProvider>();
builder.Services.AddSingleton<IVehicleListingProvider, ApiListingProvider>();
builder.Services.AddSingleton<IVehicleListingProvider, HtmlListingProvider>();
builder.Services.AddSingleton<IVehicleListingProvider, JavascriptListingProvider>();
builder.Services.AddHostedService<CollectionScheduler>();

var otlpEnabled = !string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]);
builder.Services.AddOpenTelemetry().ConfigureResource(resource => resource.AddService("VehicleRadar.Worker"))
    .WithTracing(tracing =>
    {
        tracing.AddSource(CollectionTelemetry.Name);
        if (otlpEnabled)
        {
            tracing.AddOtlpExporter();
        }
    })
    .WithMetrics(metrics =>
    {
        metrics.AddMeter(CollectionTelemetry.Name);
        if (otlpEnabled)
        {
            metrics.AddOtlpExporter();
        }
    });

var app = builder.Build();
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });
await app.RunAsync();

internal sealed class WorkerDatabaseHealth(IServiceScopeFactory scopes) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<RadarDbContext>().Database;
        return await database.CanConnectAsync(cancellationToken)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("PostgreSQL is unavailable.");
    }
}
