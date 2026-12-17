using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace VehicleRadar.Worker;

internal interface IRemoteFetcher
{
    Task<FetchedPage> FetchAsync(RemoteSource source, Uri url, CancellationToken cancellationToken);
}

internal sealed record FetchedPage(Uri Address, byte[] Body, string ContentType)
{
    public string Text
    {
        get
        {
            var type = MediaTypeHeaderValue.TryParse(ContentType, out var media) ? media : null;
            var encoding = type?.CharSet?.Trim('"').ToLowerInvariant() switch
            {
                "iso-8859-1" or "latin1" => Encoding.Latin1,
                "windows-1252" => Encoding.GetEncoding(1252),
                _ => Encoding.UTF8
            };
            return encoding.GetString(Body).TrimStart('\uFEFF');
        }
    }

    public string MediaType => (ContentType.Split(';', 2)[0]).Trim().ToLowerInvariant();
}

internal sealed class RemoteSource
{
    public RemoteSource(CollectionContext context)
    {
        EntryPoint = context.Options.GetEntryPoint(context.Source);
        Hosts = new HashSet<string>(context.Options.AllowedHosts ?? [], StringComparer.OrdinalIgnoreCase) { EntryPoint.IdnHost };
        if (Hosts.Count > 12)
        {
            throw new CollectionException("A source can allow at most 12 request hosts.");
        }
        UriPolicy.Validate(EntryPoint, Hosts);
        RequestsPerMinute = Math.Clamp(context.Options.RequestsPerMinute, 1, 60);
        MaxConcurrency = Math.Clamp(context.Source.MaxConcurrency, 1, 4);
        if (context.Options.ApiSecretName is not null && !context.Source.Provider.Equals("api", StringComparison.OrdinalIgnoreCase))
        {
            throw new CollectionException("API tokens can only be used by the API provider.");
        }
        ApiSecretName = context.Options.ApiSecretName;
    }

    public Uri EntryPoint { get; }
    public IReadOnlySet<string> Hosts { get; }
    public int RequestsPerMinute { get; }
    public int MaxConcurrency { get; }
    public string? ApiSecretName { get; }
}

internal sealed class RemoteFetcher(
    IHttpClientFactory clients,
    IConfiguration configuration,
    TimeProvider clock) : IRemoteFetcher
{
    public const string ClientName = "collector-egress";
    private const int MaxResponseBytes = 4 * 1024 * 1024;
    private const int MaxRobotsBytes = 512 * 1024;
    private const int RedirectLimit = 5;
    private readonly ConcurrentDictionary<string, DomainGate> domains = new(StringComparer.OrdinalIgnoreCase);

    public async Task<FetchedPage> FetchAsync(RemoteSource source, Uri url, CancellationToken cancellationToken)
    {
        using var client = clients.CreateClient(ClientName);
        var visited = new HashSet<Uri>();
        var secret = ReadApiSecret(source);
        for (var redirects = 0; redirects <= RedirectLimit; redirects++)
        {
            ValidateTarget(source, url, visited);
            var robots = await GetRobotsAsync(client, source, url, cancellationToken);
            if (!robots.Allows(url))
            {
                throw new CollectionException("robots.txt disallows the requested path.");
            }
            var token = url.IdnHost.Equals(source.EntryPoint.IdnHost, StringComparison.OrdinalIgnoreCase) ? secret : null;
            var response = await SendAsync(client, source, url, token, MaxResponseBytes, cancellationToken);
            if (response.Redirect is not null)
            {
                url = ResolveRedirect(url, response.Redirect);
                continue;
            }
            if (response.Status is < HttpStatusCode.OK or >= HttpStatusCode.MultipleChoices)
            {
                throw new CollectionException($"The source returned HTTP {(int)response.Status}.");
            }
            return new FetchedPage(url, response.Body, response.ContentType);
        }
        throw new CollectionException("The source exceeded the redirect limit.");
    }

    private string? ReadApiSecret(RemoteSource source)
    {
        if (string.IsNullOrWhiteSpace(source.ApiSecretName))
        {
            return null;
        }
        var name = source.ApiSecretName;
        if (name.Length > 80 || name.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '_'))
        {
            throw new CollectionException("The API token configuration name is invalid.");
        }

        var tokenConfig = configuration.GetSection($"Collection:ApiTokens:{name}");
        if (!source.EntryPoint.IdnHost.Equals(tokenConfig["Host"], StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(tokenConfig["Value"]))
        {
            throw new CollectionException("The requested API token is unavailable for this source host.");
        }
        return tokenConfig["Value"];
    }

    private async Task<RobotsRules> GetRobotsAsync(HttpClient client, RemoteSource source, Uri target, CancellationToken cancellationToken)
    {
        var gate = domains.GetOrAdd(target.IdnHost, static _ => new DomainGate());
        await gate.Robots.WaitAsync(cancellationToken);
        try
        {
            if (gate.Rules is not null && gate.RobotsExpiresAt > clock.GetUtcNow())
            {
                return gate.Rules;
            }

            var url = new Uri(target, "/robots.txt");
            var visited = new HashSet<Uri>();
            for (var redirects = 0; redirects <= RedirectLimit; redirects++)
            {
                ValidateTarget(source, url, visited);
                var response = await SendAsync(client, source, url, null, MaxRobotsBytes, cancellationToken);
                if (response.Redirect is not null)
                {
                    url = ResolveRedirect(url, response.Redirect);
                    continue;
                }
                var body = response.Status switch
                {
                    HttpStatusCode.NotFound or HttpStatusCode.Gone => "",
                    HttpStatusCode.OK when response.ContentType.StartsWith("text/plain", StringComparison.OrdinalIgnoreCase) =>
                        Encoding.UTF8.GetString(response.Body),
                    _ => throw new CollectionException("robots.txt could not be verified for this source.")
                };
                gate.Rules = RobotsRules.Parse(body);
                gate.RobotsExpiresAt = clock.GetUtcNow().AddHours(1);
                return gate.Rules;
            }
            throw new CollectionException("robots.txt exceeded the redirect limit.");
        }
        finally
        {
            gate.Robots.Release();
        }
    }

    private static void ValidateTarget(RemoteSource source, Uri url, HashSet<Uri> visited)
    {
        UriPolicy.Validate(url, source.Hosts);
        if (url.AbsoluteUri.Length > 4096 || !visited.Add(url))
        {
            throw new CollectionException("The source returned an invalid request URL or a redirect loop.");
        }
    }

    private static Uri ResolveRedirect(Uri current, Uri location)
    {
        if (!Uri.TryCreate(current, location, out var resolved))
        {
            throw new CollectionException("The source returned an invalid redirect target.");
        }
        return resolved;
    }

    private async Task<RemoteResponse> SendAsync(HttpClient client, RemoteSource source, Uri url,
        string? token, int limit, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            TimeSpan? retryDelay = null;
            var gate = domains.GetOrAdd(url.IdnHost, static _ => new DomainGate());
            // A slot is held through the body read and request starts are spaced across all sources.
            await gate.Slots.WaitAsync(cancellationToken);
            try
            {
                await gate.Starts.WaitAsync(cancellationToken);
                try
                {
                    var delay = gate.NextStart - clock.GetUtcNow();
                    if (delay > TimeSpan.Zero)
                    {
                        await Task.Delay(delay, clock, cancellationToken);
                    }
                    gate.NextStart = clock.GetUtcNow().AddMinutes(1.0 / source.RequestsPerMinute);
                }
                finally
                {
                    gate.Starts.Release();
                }

                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                if (token is not null)
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                }
                var started = Stopwatch.GetTimestamp();
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                var status = response.StatusCode;
                var tags = new TagList { { "http.response.status_code", (int)status } };
                CollectionTelemetry.HttpResponses.Add(1, tags);
                CollectionTelemetry.HttpDuration.Record(Stopwatch.GetElapsedTime(started).TotalSeconds, tags);
                var serverDelay = response.Headers.RetryAfter?.Delta ??
                    (response.Headers.RetryAfter?.Date - clock.GetUtcNow());
                if (IsTransient(status) && serverDelay > TimeSpan.Zero)
                {
                    await HonorRetryAfterAsync(gate, serverDelay.Value, cancellationToken);
                }
                if (IsTransient(status) && attempt < 2)
                {
                    retryDelay = RetryDelay(attempt);
                }
                else if (status is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or
                    HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
                {
                    return new RemoteResponse(status, response.Headers.Location ??
                        throw new CollectionException("A redirect response omitted its location."), [], "");
                }
                else if (response.IsSuccessStatusCode)
                {
                    if (response.Content.Headers.ContentLength > limit)
                    {
                        throw new CollectionException("A response exceeded the configured size limit.");
                    }
                    await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                    var body = await ReadBoundedAsync(stream, limit, cancellationToken);
                    return new RemoteResponse(status, null, body, response.Content.Headers.ContentType?.ToString() ?? "");
                }
                else
                {
                    return new RemoteResponse(status, null, [], "");
                }
            }
            catch (HttpRequestException exception) when (exception.InnerException is CollectionException policy)
            {
                throw policy;
            }
            catch (Exception exception) when (exception is HttpRequestException or IOException && attempt < 2)
            {
                retryDelay = RetryDelay(attempt);
            }
            finally
            {
                gate.Slots.Release();
            }

            if (retryDelay is not null)
            {
                await Task.Delay(retryDelay.Value, clock, cancellationToken);
            }
        }
    }

    private async Task HonorRetryAfterAsync(DomainGate gate, TimeSpan delay, CancellationToken cancellationToken)
    {
        await gate.Starts.WaitAsync(cancellationToken);
        try
        {
            var next = clock.GetUtcNow() + delay;
            if (gate.NextStart < next)
            {
                gate.NextStart = next;
            }
        }
        finally
        {
            gate.Starts.Release();
        }
    }

    internal static bool IsTransient(HttpStatusCode status) => status is HttpStatusCode.RequestTimeout or
        HttpStatusCode.TooManyRequests or HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway or
        HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;

    internal static TimeSpan RetryDelay(int attempt) =>
        TimeSpan.FromMilliseconds(300 * Math.Pow(2, attempt) + Random.Shared.Next(100, 400));

    internal static async Task<byte[]> ReadBoundedAsync(Stream stream, int sizeLimit, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int count;
        while ((count = await stream.ReadAsync(chunk, cancellationToken)) != 0)
        {
            if (buffer.Length + count > sizeLimit)
            {
                throw new CollectionException("A response exceeded the configured size limit.");
            }
            await buffer.WriteAsync(chunk.AsMemory(0, count), cancellationToken);
        }
        return buffer.ToArray();
    }

    private sealed record RemoteResponse(HttpStatusCode Status, Uri? Redirect, byte[] Body, string ContentType);

    private sealed class DomainGate
    {
        // Domain concurrency has a hard cap of one. Different domains can run concurrently.
        public SemaphoreSlim Slots { get; } = new(1);
        public SemaphoreSlim Starts { get; } = new(1);
        public SemaphoreSlim Robots { get; } = new(1);
        public DateTimeOffset NextStart { get; set; }
        public DateTimeOffset RobotsExpiresAt { get; set; }
        public RobotsRules? Rules { get; set; }
    }
}
