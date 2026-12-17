using System.Text;
using Microsoft.Playwright;

namespace VehicleRadar.Worker;

internal sealed class JavascriptListingProvider(IRemoteFetcher fetcher, IConfiguration configuration)
    : RemoteListingProvider(fetcher)
{
    public override string Name => "javascript";

    protected override async Task<(ParsedPage Parsed, Uri Location)> FetchPageAsync(IRemoteFetcher fetcher, RemoteSource source,
        Uri url, CollectionOptions options, CancellationToken cancellationToken)
    {
        if (!configuration.GetValue("Collection:EnableBrowser", false))
        {
            throw new CollectionException("JavaScript collection is disabled in the worker configuration.");
        }
        if (string.IsNullOrWhiteSpace(options.WaitSelector) || options.ApiSecretName is not null ||
            options.DetailSelector is not null)
        {
            throw new CollectionException("JavaScript collection requires a readiness selector and an unauthenticated inventory page.");
        }

        var main = await fetcher.FetchAsync(source, url, cancellationToken);
        HtmlListingProvider.ValidateHtml(main);
        try
        {
            using var playwright = await Playwright.CreateAsync().WaitAsync(cancellationToken);
            await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
            {
                Headless = true,
                ChromiumSandbox = true,
                Proxy = new Proxy { Server = "http://unreachable.invalid:9", Bypass = "<-loopback>" },
                Args =
                [
                    "--host-resolver-rules=MAP * ~NOTFOUND",
                    "--disable-quic",
                    "--disable-background-networking",
                    "--force-webrtc-ip-handling-policy=disable_non_proxied_udp"
                ]
            }).WaitAsync(cancellationToken);
            await using var browserContext = await browser.NewContextAsync(new BrowserNewContextOptions
            {
                ServiceWorkers = ServiceWorkerPolicy.Block,
                AcceptDownloads = false,
                Permissions = []
            }).WaitAsync(cancellationToken);
            await browserContext.RouteWebSocketAsync("**/*", socket => socket.CloseAsync()).WaitAsync(cancellationToken);

            var mainServed = 0;
            var requests = 0;
            var failedResources = 0;
            await browserContext.RouteAsync("**/*", async route =>
            {
                var request = route.Request;
                if (request.Method != "GET" || request.ResourceType is not ("document" or "script" or "xhr" or "fetch") ||
                    !Uri.TryCreate(request.Url, UriKind.Absolute, out var target) || !source.Hosts.Contains(target.IdnHost))
                {
                    await route.AbortAsync();
                    return;
                }
                try
                {
                    FetchedPage reply;
                    if (request.ResourceType == "document")
                    {
                        if (target != main.Address || Interlocked.Exchange(ref mainServed, 1) != 0)
                        {
                            await route.AbortAsync();
                            return;
                        }
                        reply = main;
                    }
                    else
                    {
                        if (Interlocked.Increment(ref requests) > 50)
                        {
                            Interlocked.Increment(ref failedResources);
                            await route.AbortAsync();
                            return;
                        }
                        reply = await fetcher.FetchAsync(source, target, cancellationToken);
                        if (!reply.Address.IdnHost.Equals(target.IdnHost, StringComparison.OrdinalIgnoreCase))
                        {
                            Interlocked.Increment(ref failedResources);
                            await route.AbortAsync();
                            return;
                        }
                    }
                    await route.FulfillAsync(new RouteFulfillOptions
                    {
                        Status = 200,
                        ContentType = reply.ContentType,
                        BodyBytes = reply.Body,
                        Headers = new Dictionary<string, string> { ["x-content-type-options"] = "nosniff" }
                    });
                }
                catch (Exception exception) when (exception is CollectionException or HttpRequestException or
                    IOException or PlaywrightException or OperationCanceledException)
                {
                    Interlocked.Increment(ref failedResources);
                    try
                    {
                        await route.AbortAsync();
                    }
                    catch (PlaywrightException)
                    {
                        // A context closed by an expired collection deadline already aborted the request.
                    }
                }
            }).WaitAsync(cancellationToken);

            var page = await browserContext.NewPageAsync().WaitAsync(cancellationToken);
            await page.GotoAsync(main.Address.AbsoluteUri, new PageGotoOptions
                { WaitUntil = WaitUntilState.DOMContentLoaded }).WaitAsync(cancellationToken);
            await page.Locator(options.WaitSelector).First.WaitForAsync(new LocatorWaitForOptions
                { State = WaitForSelectorState.Attached }).WaitAsync(cancellationToken);
            var html = await page.ContentAsync().WaitAsync(cancellationToken);
            if (Encoding.UTF8.GetByteCount(html) > 4 * 1024 * 1024)
            {
                throw new CollectionException("The rendered page exceeded the size limit.");
            }
            var parsed = HtmlPageReader.Read(html, options, main.Address);
            return (parsed with { Rejected = parsed.Rejected + failedResources }, main.Address);
        }
        catch (PlaywrightException)
        {
            throw new CollectionException("The browser could not render the inventory or find the readiness selector.");
        }
    }
}
