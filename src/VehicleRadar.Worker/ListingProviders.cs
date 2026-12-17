using System.Text;
using System.Text.Json;
using Microsoft.VisualBasic.FileIO;
using VehicleRadar.Infrastructure;

namespace VehicleRadar.Worker;

internal sealed class ListingBatch
{
    private readonly Dictionary<string, ListingObservation> listings = new(StringComparer.Ordinal);
    private string? diagnostic;

    public int Count => listings.Count;

    public void Append(ParsedPage page)
    {
        foreach (var listing in page.Listings)
        {
            if (listings.Count == 25_000 && !listings.ContainsKey(listing.ExternalId))
            {
                Flag("The inventory exceeded the collection listing limit.");
                break;
            }
            if (!listings.TryAdd(listing.ExternalId, listing))
            {
                var first = listings[listing.ExternalId];
                if (first.Price != listing.Price || first.IsAvailable != listing.IsAvailable ||
                    first.Brand != listing.Brand || first.Model != listing.Model)
                {
                    Flag("The same external listing ID had conflicting values.");
                }
            }
        }
        if (page.Rejected > 0)
        {
            Flag("The source returned listing rows that could not be parsed.");
        }
    }

    public void Flag(string message) => diagnostic ??= message;

    public CollectionResult Result(bool fullInventory, DateTimeOffset? observedAt = null) =>
        new(listings.Values, fullInventory && diagnostic is null, diagnostic, observedAt);
}

internal abstract class RemoteListingProvider(IRemoteFetcher fetcher) : IVehicleListingProvider
{
    public abstract string Name { get; }

    public async Task<CollectionResult> CollectAsync(CollectionContext context, CancellationToken cancellationToken)
    {
        var remote = new RemoteSource(context);
        var batch = new ListingBatch();
        var current = remote.EntryPoint;
        var visited = new HashSet<Uri>();
        var limit = Math.Clamp(context.Options.MaxPages, 1, 100);
        for (var pageNumber = 0; pageNumber < limit; pageNumber++)
        {
            try
            {
                current = new UriBuilder(current) { Fragment = "" }.Uri;
                if (!visited.Add(current))
                {
                    throw new CollectionException("The inventory returned a pagination loop.");
                }
                var page = await FetchPageAsync(fetcher, remote, current, context.Options, cancellationToken);
                if (!page.Parsed.Recognized)
                {
                    throw new CollectionException("The response did not match the expected listing format.");
                }
                batch.Append(page.Parsed);
                if (string.IsNullOrWhiteSpace(page.Parsed.Next))
                {
                    return batch.Result(context.Options.InventoryIsComplete);
                }
                if (!Uri.TryCreate(page.Location, page.Parsed.Next, out current))
                {
                    throw new CollectionException("The source returned an invalid pagination URL.");
                }
                UriPolicy.Validate(current, remote.Hosts);
            }
            catch (Exception exception) when (exception is CollectionException or HttpRequestException or IOException or JsonException)
            {
                if (batch.Count == 0)
                {
                    throw;
                }
                batch.Flag(exception is CollectionException ? exception.Message : "A later inventory page could not be read.");
                return batch.Result(false);
            }
        }
        batch.Flag("The collection reached the configured page limit.");
        return batch.Result(false);
    }

    protected abstract Task<(ParsedPage Parsed, Uri Location)> FetchPageAsync(IRemoteFetcher fetcher, RemoteSource source,
        Uri url, CollectionOptions options, CancellationToken cancellationToken);
}

internal sealed class ApiListingProvider(IRemoteFetcher fetcher) : RemoteListingProvider(fetcher)
{
    public override string Name => "api";

    protected override async Task<(ParsedPage Parsed, Uri Location)> FetchPageAsync(IRemoteFetcher fetcher, RemoteSource source,
        Uri url, CollectionOptions options, CancellationToken cancellationToken)
    {
        var response = await fetcher.FetchAsync(source, url, cancellationToken);
        if (response.MediaType is not ("application/json" or "text/json") && !response.MediaType.EndsWith("+json"))
        {
            throw new CollectionException("The API did not return a JSON response.");
        }
        return (JsonPageReader.Read(response.Text, options, response.Address), response.Address);
    }
}

internal sealed class HtmlListingProvider(IRemoteFetcher fetcher) : RemoteListingProvider(fetcher)
{
    public override string Name => "html";

    protected override async Task<(ParsedPage Parsed, Uri Location)> FetchPageAsync(IRemoteFetcher fetcher, RemoteSource source,
        Uri url, CollectionOptions options, CancellationToken cancellationToken)
    {
        var response = await fetcher.FetchAsync(source, url, cancellationToken);
        ValidateHtml(response);
        if (options.DetailSelector is null)
        {
            return (HtmlPageReader.Read(response.Text, options, response.Address), response.Address);
        }

        var links = HtmlPageReader.ReadDetailLinks(response.Text, options);
        if (links.Links.Length > 250)
        {
            throw new CollectionException("An inventory page exceeded the detail-link limit.");
        }
        var results = new ParsedPage?[links.Links.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, links.Links.Length),
            new ParallelOptions { MaxDegreeOfParallelism = source.MaxConcurrency, CancellationToken = cancellationToken },
            async (index, token) =>
            {
                try
                {
                    if (!Uri.TryCreate(response.Address, links.Links[index], out var location))
                    {
                        return;
                    }
                    var detail = await fetcher.FetchAsync(source, location, token);
                    ValidateHtml(detail);
                    results[index] = HtmlPageReader.Read(detail.Text, options, detail.Address);
                }
                catch (Exception exception) when (exception is CollectionException or HttpRequestException or IOException)
                {
                    // A failed detail page produces a partial result. Other detail pages are still useful.
                }
            });
        var found = results.OfType<ParsedPage>().SelectMany(page => page.Listings).ToArray();
        var rejected = links.Rejected + results.Sum(result => result is null || !result.Recognized || result.Listings.Count == 0
            ? 1 : result.Rejected);
        if (rejected > 0 && found.Length == 0)
        {
            throw new CollectionException("The source detail pages could not be read.");
        }
        return (new ParsedPage(found, links.Next, links.Links.Length > 0 || links.IsEmpty, rejected), response.Address);
    }

    internal static void ValidateHtml(FetchedPage response)
    {
        if (response.MediaType is not ("text/html" or "application/xhtml+xml"))
        {
            throw new CollectionException("The source did not return an HTML document.");
        }
    }
}

internal sealed class FileListingProvider(IConfiguration configuration) : IVehicleListingProvider
{
    private const int MaxFileBytes = 16 * 1024 * 1024;
    public string Name => "file";

    public async Task<CollectionResult> CollectAsync(CollectionContext context, CancellationToken cancellationToken)
    {
        var options = context.Options;
        var name = options.FileName;
        if (string.IsNullOrWhiteSpace(name) || name.Length > 120 || name.StartsWith('.') ||
            name.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('.' or '-' or '_')))
        {
            throw new CollectionException("Provide a file name in the configured import directory.");
        }
        var extension = Path.GetExtension(name).ToLowerInvariant();
        if (extension is not (".csv" or ".json"))
        {
            throw new CollectionException("The import must be a CSV or JSON file.");
        }
        var directory = configuration["Collection:ImportDirectory"];
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new CollectionException("The worker import directory has not been configured.");
        }
        var path = Path.Combine(Path.GetFullPath(directory), name);
        var info = new FileInfo(path);
        if (!info.Exists || info.Attributes.HasFlag(FileAttributes.ReparsePoint) || info.Length > MaxFileBytes)
        {
            throw new CollectionException("The import file is missing, too large, or a symbolic link.");
        }

        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 16384, FileOptions.Asynchronous);
        var bytes = await RemoteFetcher.ReadBoundedAsync(input, MaxFileBytes, cancellationToken);
        var contents = new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF');
        var page = extension == ".csv" ? ReadCsv(contents, options, cancellationToken) : JsonPageReader.Read(contents, options);
        if (!page.Recognized || !string.IsNullOrWhiteSpace(page.Next))
        {
            throw new CollectionException("The import file did not match the expected complete file format.");
        }
        var batch = new ListingBatch();
        batch.Append(page);
        return batch.Result(options.InventoryIsComplete);
    }

    internal static ParsedPage ReadCsv(string contents, CollectionOptions options, CancellationToken cancellationToken)
    {
        var header = contents.Split('\n', 2)[0];
        using var parser = new TextFieldParser(new StringReader(contents));
        parser.SetDelimiters(header.Contains(';') ? ";" : ",");
        parser.HasFieldsEnclosedInQuotes = true;
        var columns = parser.ReadFields();
        if (columns is null || columns.Length is < 3 or > 100 || columns.Distinct(StringComparer.OrdinalIgnoreCase).Count() != columns.Length)
        {
            return new ParsedPage([], null, false);
        }
        var indices = columns.Select((column, index) => (column, index))
            .ToDictionary(column => column.column, column => column.index, StringComparer.OrdinalIgnoreCase);
        if (!new[] { "externalId", "originalUrl" }.Any(field => indices.ContainsKey(options.Fields.GetValueOrDefault(field, field))))
        {
            return new ParsedPage([], null, false);
        }

        var listings = new List<ListingObservation>();
        var rejected = 0;
        while (!parser.EndOfData)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (listings.Count + rejected == 25_000)
            {
                throw new CollectionException("The import file exceeded the listing limit.");
            }
            string[]? row;
            try
            {
                row = parser.ReadFields();
            }
            catch (MalformedLineException)
            {
                rejected++;
                continue;
            }
            if (row is null || row.Length != columns.Length)
            {
                rejected++;
                continue;
            }
            var observation = ListingReader.Read(field => indices.TryGetValue(options.Fields.GetValueOrDefault(field, field), out var index)
                ? row[index] : options.Defaults.GetValueOrDefault(field));
            if (observation is null)
            {
                rejected++;
            }
            else
            {
                listings.Add(observation);
            }
        }
        return new ParsedPage(listings, null, true, rejected);
    }
}

internal sealed class DemoListingProvider(TimeProvider clock) : IVehicleListingProvider
{
    public const string ProviderName = "demo";
    public const string ReferenceSource = "Tabela demonstrativa Radar";
    public string Name => ProviderName;

    public async Task<CollectionResult> CollectAsync(CollectionContext context, CancellationToken cancellationToken)
    {
        if (!context.Source.IsDemo)
        {
            throw new CollectionException("The demonstration provider requires a demonstration source.");
        }
        var baseline = context.Source.LastSuccessfulRunAt is null;
        var fixture = baseline ? "demo-baseline.json" : "demo-current.json";
        await using var stream = typeof(DemoListingProvider).Assembly
            .GetManifestResourceStream($"VehicleRadar.Worker.Fixtures.{fixture}")!;
        using var reader = new StreamReader(stream);
        var page = JsonPageReader.Read(await reader.ReadToEndAsync(cancellationToken), new CollectionOptions());
        return new CollectionResult(page.Listings, true, ObservedAt: baseline ? clock.GetUtcNow().AddDays(-12) : null);
    }

    public static Task<int> SeedReferencePricesAsync(ReferenceService references, CancellationToken cancellationToken) =>
        references.ImportAsync([
            CreateReference("Hyundai", "HB20", "Comfort Plus 1.6", 2018, 54_300m),
            CreateReference("Fiat", "Argo", "Drive 1.0", 2022, 60_100m),
            CreateReference("Toyota", "Corolla", "XEi 2.0", 2021, 119_900m)
        ], cancellationToken);

    private static ReferencePrice CreateReference(string brand, string model, string version, int year, decimal price) => new()
    {
        Source = ReferenceSource,
        IsDemo = true,
        Month = new DateOnly(2026, 12, 1),
        Brand = brand,
        Model = model,
        Version = version,
        Fuel = "Flex",
        ModelYear = year,
        Price = price
    };
}
