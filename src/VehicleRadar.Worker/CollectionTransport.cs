using System.Net;

namespace VehicleRadar.Worker;

internal static class CollectionTransport
{
    public static IServiceCollection AddCollectionTransport(this IServiceCollection services)
    {
        services.AddHttpClient(RemoteFetcher.ClientName, client =>
            {
                client.Timeout = Timeout.InfiniteTimeSpan;
                client.DefaultRequestVersion = HttpVersion.Version11;
                client.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact;
                client.DefaultRequestHeaders.UserAgent.ParseAdd("VehicleRadar/1.0");
            }).RemoveAllLoggers()
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                UseProxy = false,
                AutomaticDecompression = DecompressionMethods.All,
                ConnectTimeout = TimeSpan.FromSeconds(10),
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                MaxResponseHeadersLength = 32,
                ConnectCallback = UriPolicy.ConnectAsync
            });
        return services.AddSingleton<IRemoteFetcher, RemoteFetcher>();
    }
}
