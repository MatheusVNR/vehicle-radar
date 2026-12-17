using System.Net;
using System.Net.Sockets;

namespace VehicleRadar.Worker;

public static class UriPolicy
{
    public static bool IsPublicWebUri(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme is "http" or "https" && uri.IsDefaultPort &&
        uri.UserInfo.Length == 0 && uri.HostNameType == UriHostNameType.Dns &&
        uri.IdnHost.Contains('.') && !uri.IdnHost.EndsWith('.') &&
        !LocalNames.Any(suffix => uri.IdnHost.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));

    private static readonly string[] LocalNames =
        [".localhost", ".local", ".internal", ".test", ".invalid", ".example", ".onion", ".home.arpa"];

    internal static void Validate(Uri uri, IReadOnlySet<string> allowedHosts)
    {
        if (!IsPublicWebUri(uri) || uri.Scheme != Uri.UriSchemeHttps || !allowedHosts.Contains(uri.IdnHost))
        {
            throw new CollectionException("A request target failed the HTTPS and source-host policy.");
        }
    }

    public static bool IsPublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }
        var bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return bytes[0] switch
            {
                0 or 10 or 127 or >= 224 => false,
                100 when bytes[1] is >= 64 and <= 127 => false,
                169 when bytes[1] == 254 => false,
                172 when bytes[1] is >= 16 and <= 31 => false,
                192 when bytes[1] == 168 ||
                    (bytes[1] == 0 && bytes[2] is 0 or 2) ||
                    (bytes[1] == 88 && bytes[2] == 99) => false,
                198 when bytes[1] is 18 or 19 || (bytes[1] == 51 && bytes[2] == 100) => false,
                203 when bytes[1] == 0 && bytes[2] == 113 => false,
                _ => true
            };
        }

        return address.AddressFamily == AddressFamily.InterNetworkV6 &&
            (bytes[0] & 0xe0) == 0x20 &&
            !(bytes[0] == 0x20 && bytes[1] == 0x01 &&
                (bytes[2] < 0x02 || (bytes[2] == 0x0d && bytes[3] == 0xb8))) &&
            !(bytes[0] == 0x20 && bytes[1] == 0x02) &&
            !(bytes[0] == 0x3f && bytes[1] == 0xff && (bytes[2] & 0xf0) == 0);
    }

    internal static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var endpoint = context.DnsEndPoint;
        var addresses = await Dns.GetHostAddressesAsync(endpoint.Host, cancellationToken);
        if (addresses.Length == 0 || addresses.Any(address => !IsPublicAddress(address)))
        {
            throw new CollectionException("A request target resolved to a restricted address.");
        }

        // The connection uses the addresses checked above. TLS still validates the original host.
        foreach (var address in addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, endpoint.Port), cancellationToken);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException)
            {
                socket.Dispose();
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
        throw new HttpRequestException("The source did not accept an HTTPS connection.");
    }
}
