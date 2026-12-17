using System.Net;
using System.Text;
using Microsoft.Extensions.Configuration;
using VehicleRadar.Infrastructure;
using VehicleRadar.Worker;

namespace VehicleRadar.CollectorTests;

public sealed class ProviderTests
{
    private static readonly Uri Inventory = new("https://inventory.radardemo.com/estoque");
    private static readonly CollectionOptions FeedOptions = new()
    {
        AuthorizationReference = "Synthetic feed fixture",
        InventoryIsComplete = true,
        ItemsPath = "stock.items",
        NextPath = "stock.next",
        Fields = new()
        {
            ["externalId"] = "id", ["brand"] = "make", ["model"] = "vehicle", ["price"] = "gross", ["originalUrl"] = "link"
        }
    };

    [Fact]
    public void HtmlExtractsMappedValuesAndRejectsRowsWithMissingIdentity()
    {
        var options = new CollectionOptions
        {
            ItemSelector = ".card",
            NextPattern = "^http://inventory\\.radardemo\\.com(/estoque/p/[0-9]+)$",
            Fields = new()
            {
                ["externalId"] = "::attr(data-id)", ["brand"] = ".vehicle", ["model"] = ".vehicle",
                ["price"] = ".price", ["originalUrl"] = ".details::attr(href)"
            },
            FieldPatterns = new() { ["brand"] = "^(\\S+)\\s+", ["model"] = "^\\S+\\s+(.+)$" }
        };
        var page = HtmlPageReader.Read(Fixture("card-inventory.html"), options, Inventory);

        Assert.True(page.Recognized);
        Assert.Equal("/estoque/p/2", page.Next);
        Assert.Equal(1, page.Rejected);
        Assert.Collection(page.Listings,
            first =>
            {
                Assert.Equal("fixture-1", first.ExternalId);
                Assert.Equal("FIAT", first.Brand);
                Assert.Equal("ARGO", first.Model);
                Assert.Equal(62_900m, first.Price);
                Assert.Equal("https://inventory.radardemo.com/anuncio/fixture-1", first.OriginalUrl);
            },
            second =>
            {
                Assert.Null(second.Price);
                Assert.Empty(second.OriginalUrl);
            });
    }

    [Fact]
    public void HtmlLayoutChangeRequiresAnExplicitEmptyMarker()
    {
        var options = new CollectionOptions { ItemSelector = ".card", EmptySelector = "[data-empty-inventory]" };
        var changed = HtmlPageReader.Read("<main><div class='redesigned'>Estoque</div></main>", options, Inventory);
        var empty = HtmlPageReader.Read("<main><p data-empty-inventory>Estoque vazio</p></main>", options, Inventory);

        Assert.False(changed.Recognized);
        Assert.True(empty.Recognized);
        Assert.Empty(empty.Listings);
    }

    [Fact]
    public void HtmlReadsVehicleJsonLdNestedInAnItemList()
    {
        var page = HtmlPageReader.Read(Fixture("structured-inventory.html"), new CollectionOptions(), Inventory);
        var observation = Assert.Single(page.Listings);

        Assert.True(page.Recognized);
        Assert.Equal("fixture-structured-1", observation.ExternalId);
        Assert.Equal(2020, observation.ModelYear);
        Assert.Equal(59_000.5m, observation.Price);
        Assert.True(observation.IsAvailable);
    }

    [Fact]
    public async Task ApiFollowsPaginationAndDeduplicatesRows()
    {
        var fetcher = new FixtureFetcher(request => Json(request, request.Query.Length == 0
            ? "feed-page-one.json" : "feed-page-two.json"));
        var result = await new ApiListingProvider(fetcher).CollectAsync(Context("api", FeedOptions), TestContextToken);

        Assert.True(result.IsComplete);
        Assert.Null(result.Diagnostic);
        Assert.Equal(new[] { "", "?page=2" }, fetcher.Requests.Select(request => request.Query));
        Assert.Equal(3, result.Listings.Count);
        Assert.Null(result.Listings.Single(listing => listing.ExternalId == "fixture-c").Price);
    }

    [Theory]
    [InlineData("text/html", "<main>Unavailable</main>")]
    [InlineData("application/json", "{ malformed")]
    [InlineData("application/json", "{\"unexpected\": []}")]
    [InlineData("application/json", "{\"stock\": {\"items\":[],\"next\":\"/estoque\"}}")]
    public async Task ApiRetainsEarlierRecordsAndMarksLaterPageFailureAsIncomplete(string contentType, string body)
    {
        var fetcher = new FixtureFetcher(request => request.Query.Length == 0
            ? Json(request, "feed-page-one.json")
            : new FetchedPage(request, Encoding.UTF8.GetBytes(body), contentType));
        var result = await new ApiListingProvider(fetcher).CollectAsync(Context("api", FeedOptions), TestContextToken);

        Assert.False(result.IsComplete);
        Assert.NotNull(result.Diagnostic);
        Assert.Equal(2, result.Listings.Count);
    }

    [Fact]
    public void ConflictingDuplicatesPreventCompleteness()
    {
        var batch = new ListingBatch();
        var first = new ListingObservation { ExternalId = "fixture-1", Brand = "Honda", Model = "City", Price = 20_000m };
        var later = new ListingObservation { ExternalId = "fixture-1", Brand = "Honda", Model = "City", Price = 25_000m };
        batch.Append(new ParsedPage([first, later], null, true));

        var result = batch.Result(true);
        Assert.False(result.IsComplete);
        Assert.NotNull(result.Diagnostic);
        Assert.Same(first, Assert.Single(result.Listings));
    }

    [Fact]
    public void CsvAcceptsQuotedBrazilianPricesAndRejectsMalformedRows()
    {
        var page = FileListingProvider.ReadCsv("""
            externalId;brand;model;price
            test-1;Fiat;Argo;"54.900,00"
            test-2;Honda;City
            """, new CollectionOptions(), TestContextToken);

        Assert.True(page.Recognized);
        Assert.Equal(1, page.Rejected);
        Assert.Equal(54_900m, Assert.Single(page.Listings).Price);
    }

    [Fact]
    public async Task RemoteFetcherRetriesTransientFailuresAndHonorsRobots()
    {
        var handler = new FixtureHttpHandler();
        var fetcher = new RemoteFetcher(handler, new ConfigurationBuilder().Build(), new SteppingClock());
        var source = new RemoteSource(Context("api", FeedOptions));
        var response = await fetcher.FetchAsync(source, Inventory, TestContextToken);

        Assert.Contains("fixture", response.Text);
        Assert.Equal(new[] { "/robots.txt", "/estoque", "/estoque" }, handler.Requests);
        await Assert.ThrowsAsync<CollectionException>(() => fetcher.FetchAsync(source, new Uri(Inventory, "/privado"), TestContextToken));
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public void RobotsSpecificGroupAndLongestRuleTakePrecedence()
    {
        var rules = RobotsRules.Parse("""
            User-agent: *
            Disallow: /

            User-agent: UnrelatedAgent
            Disallow:

            User-agent: VehicleRadar
            Disallow: /estoque/privado
            Allow: /estoque/privado/publico$
            """);

        Assert.True(rules.Allows(Inventory));
        Assert.False(rules.Allows(new Uri(Inventory, "/estoque/privado")));
        Assert.True(rules.Allows(new Uri(Inventory, "/estoque/privado/publico")));
        Assert.False(rules.Allows(new Uri(Inventory, "/estoque/privado/publico?child=1")));
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("169.254.169.254")]
    [InlineData("100.64.0.1")]
    [InlineData("::ffff:192.168.1.1")]
    [InlineData("fd00::1")]
    public void EgressRejectsRestrictedAddresses(string address) => Assert.False(UriPolicy.IsPublicAddress(IPAddress.Parse(address)));

    [Theory]
    [InlineData("https://inventory.radardemo.com:444/estoque")]
    [InlineData("http://inventory.radardemo.com/estoque")]
    [InlineData("https://other.radardemo.com/estoque")]
    [InlineData("https://login@inventory.radardemo.com/estoque")]
    public void EgressRequiresHttpsAndAllowedHosts(string url) =>
        Assert.Throws<CollectionException>(() => UriPolicy.Validate(new Uri(url), new HashSet<string> { Inventory.Host }));

    [Fact]
    public async Task DemoProvidesLabeledBaselineAndCurrentPriceReductions()
    {
        var provider = new DemoListingProvider(TimeProvider.System);
        var source = new CollectionSource { Provider = "demo", IsDemo = true };
        var context = new CollectionContext(source, new CollectionOptions());
        var baseline = await provider.CollectAsync(context, TestContextToken);
        source.LastSuccessfulRunAt = DateTimeOffset.UtcNow;
        var current = await provider.CollectAsync(context, TestContextToken);

        Assert.True(baseline.IsComplete);
        Assert.True(current.IsComplete);
        Assert.NotNull(baseline.ObservedAt);
        Assert.All(current.Listings, item => Assert.StartsWith("demo-", item.ExternalId));
        var baselinePrices = baseline.Listings.ToDictionary(item => item.ExternalId, item => item.Price);
        Assert.Equal(3, current.Listings.Count(item => item.Price < baselinePrices[item.ExternalId]));
    }

    private static CancellationToken TestContextToken => CancellationToken.None;

    private static CollectionContext Context(string provider, CollectionOptions options) =>
        new(new CollectionSource { Endpoint = Inventory.AbsoluteUri, Provider = provider }, options);

    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    private static FetchedPage Json(Uri path, string fixture) => new(path, Encoding.UTF8.GetBytes(Fixture(fixture)), "application/json");

    private sealed class FixtureFetcher(Func<Uri, FetchedPage> reply) : IRemoteFetcher
    {
        public List<Uri> Requests { get; } = [];

        public Task<FetchedPage> FetchAsync(RemoteSource source, Uri url, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(url);
            return Task.FromResult(reply(url));
        }
    }

    private sealed class FixtureHttpHandler : HttpMessageHandler, IHttpClientFactory
    {
        public List<string> Requests { get; } = [];

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Requests.Add(path);
            var response = path == "/robots.txt"
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("User-agent: *\nDisallow: /privado") }
                : Requests.Count == 2 ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"fixture\":true}", Encoding.UTF8, "application/json") };
            return Task.FromResult(response);
        }
    }

    private sealed class SteppingClock : TimeProvider
    {
        private long minute;

        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddMinutes(Interlocked.Increment(ref minute));
    }
}
