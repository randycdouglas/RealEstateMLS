using System.Net;
using System.Net.Sockets;

namespace ListingSearch.Web.Common;

// Origin: BeautifulDayRealty src/BeautifulDay.Web/Common/ClientAddress.cs at commit 342e38c, copied once (architecture 1.2); namespace only changed. Owned here.

/// <summary>
/// The visitor's address (D1.2): <c>CF-Connecting-IP</c> when the connection comes from a trusted proxy and the header holds
/// exactly one valid IP address; otherwise the connection's own remote address. <c>X-Forwarded-For</c> is never read.
/// </summary>
public static class ClientAddress
{
    public const string Header = "CF-Connecting-IP";

    public static IPAddress? Resolve(HttpContext context, TrustedProxies trusted) =>
        Resolve(context.Connection.RemoteIpAddress, context.Request.Headers[Header], trusted);

    public static IPAddress? Resolve(IPAddress? remote, Microsoft.Extensions.Primitives.StringValues header, TrustedProxies trusted)
    {
        if (!trusted.IsTrusted(remote) || header.Count != 1) return remote;
        var value = (header[0] ?? "").Trim();
        if (value.Length == 0 || value.Contains(',') || !IPAddress.TryParse(value, out var address)) return remote;
        // IPAddress.TryParse accepts shorthand such as "1"; a real address has a dotted quad or colons.
        if (address.AddressFamily == AddressFamily.InterNetwork && value.Count(c => c == '.') != 3) return remote;
        if (address.AddressFamily == AddressFamily.InterNetworkV6 && !value.Contains(':')) return remote;
        return address;
    }
}
