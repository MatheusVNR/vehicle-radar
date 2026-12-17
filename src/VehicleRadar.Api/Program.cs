using System.Diagnostics;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using VehicleRadar.Api;
using VehicleRadar.Infrastructure;

var builder = WebApplication.CreateBuilder(args);
var cs = builder.Configuration.GetConnectionString("Radar")
    ?? throw new InvalidOperationException("ConnectionStrings:Radar must be configured.");
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole();
builder.Services.AddRadarInfrastructure(cs, builder.Configuration.GetSection("Scoring"));
builder.Services.AddIdentity<IdentityUser, IdentityRole>(options =>
{
    options.User.RequireUniqueEmail = true;
    options.Password.RequiredLength = 10;
    options.Lockout.MaxFailedAccessAttempts = 5;
}).AddEntityFrameworkStores<RadarDbContext>();
builder.Services.ConfigureApplicationCookie(o =>
{
    o.Cookie.Name = "radar.session";
    o.Cookie.HttpOnly = true;
    o.Cookie.SameSite = SameSiteMode.Strict;
    o.Cookie.SecurePolicy = builder.Configuration.GetValue<bool>("Cookies:RequireHttps")
        ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
    o.ExpireTimeSpan = TimeSpan.FromHours(12);
    o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = 401; return Task.CompletedTask; };
    o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
});
builder.Services.AddAuthorizationBuilder().AddPolicy("admin", policy => policy.RequireRole("Admin"));
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 2_000_000);
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = 429;
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext,string>(ctx =>
        RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "local",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 900, Window = TimeSpan.FromMinutes(1) }));
    options.AddFixedWindowLimiter("accounts", opts => { opts.PermitLimit = 75; opts.Window = TimeSpan.FromMinutes(1); });
});
var otel = builder.Services.AddOpenTelemetry().ConfigureResource(r => r.AddService("vehicle-radar-api"));
otel.WithTracing(t =>
{
    t.AddAspNetCoreInstrumentation();
    if (builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"] is not null) t.AddOtlpExporter();
}).WithMetrics(m =>
{
    m.AddAspNetCoreInstrumentation().AddMeter("Microsoft.AspNetCore.Diagnostics");
    if (builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"] is not null) m.AddOtlpExporter();
});
var app = builder.Build();
app.UseExceptionHandler();
app.Use(async (ctx, next) =>
{
    ctx.Response.Headers["X-Correlation-ID"] = Activity.Current?.TraceId.ToString() ?? ctx.TraceIdentifier;
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    // A foreign origin cannot set this custom header without a successful CORS preflight.
    if (HttpMethods.IsPost(ctx.Request.Method) || HttpMethods.IsPut(ctx.Request.Method) || HttpMethods.IsDelete(ctx.Request.Method))
    {
        if (ctx.Request.Headers["X-Radar-Request"] != "1")
        {
            ctx.Response.StatusCode = 403;
            return;
        }
    }
    try { await next(); }
    catch (InputException e) when (!ctx.Response.HasStarted)
    { await Results.Problem(detail: e.Message, statusCode: 400).ExecuteAsync(ctx); }
});
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapOpenApi();
app.MapGet("/health", async (RadarDbContext db, CancellationToken ct) =>
    await db.Database.CanConnectAsync(ct) ? Results.Ok(new { status = "healthy" }) : Results.Json(new { status = "unavailable" }, statusCode: 503));
Catalog.Map(app);
Accounts.Map(app);
Admin.Map(app);
await using (var scope = app.Services.CreateAsyncScope())
{
    await scope.ServiceProvider.GetRequiredService<RadarDbContext>().Database.MigrateAsync();
    await Accounts.BootstrapAsync(scope.ServiceProvider, builder.Configuration);
}
await app.RunAsync();

public partial class Program {}
