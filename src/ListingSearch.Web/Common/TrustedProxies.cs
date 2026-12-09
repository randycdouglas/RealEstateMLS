using System.Net;

namespace ListingSearch.Web.Common;

// Origin: BeautifulDayRealty src/BeautifulDay.Web/Common/TrustedProxies.cs at commit 342e38c, copied once (architecture 1.2); namespace only changed. Owned here.

/// <summary>
/// The one list of proxy addresses whose forwarded headers are believed (D1.2), built from
/// <c>ForwardedHeaders:KnownNetworks</c> (CIDR) and <c>ForwardedHeaders:KnownProxies</c> (single addresses).
/// Nothing is trusted by default. A malformed entry is skipped here and reported in <see cref="Errors"/> for the startup checks.
/// </summary>
public sealed class TrustedProxies
{
    private readonly List<IPNetwork> networks = [];
    private readonly HashSet<IPAddress> proxies = [];
    private readonly List<string> errors = [];

    public TrustedProxies(IConfiguration config)
    {
        foreach (var entry in Entries(config, "ForwardedHeaders:KnownNetworks"))
        {
            if (IPNetwork.TryParse(entry, out var network)) networks.Add(network);
            else errors.Add($"ForwardedHeaders:KnownNetworks has an entry that is not a CIDR range: '{entry}'.");
        }
        foreach (var entry in Entries(config, "ForwardedHeaders:KnownProxies"))
        {
            if (IPAddress.TryParse(entry, out var address)) proxies.Add(Normalize(address));
            else errors.Add($"ForwardedHeaders:KnownProxies has an entry that is not an IP address: '{entry}'.");
        }
    }

    public IReadOnlyList<IPNetwork> Networks => networks;
    public IReadOnlyCollection<IPAddress> Proxies => proxies;
    public IReadOnlyList<string> Errors => errors;
    public bool IsEmpty => networks.Count == 0 && proxies.Count == 0;

    public bool IsTrusted(IPAddress? address)
    {
        if (address is null) return false;
        address = Normalize(address);
        if (proxies.Contains(address)) return true;
        foreach (var network in networks)
        {
            if (network.Contains(address)) return true;
        }
        return false;
    }

    /// <summary>IPv4-mapped IPv6 addresses are compared as IPv4.</summary>
    internal static IPAddress Normalize(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    private static IEnumerable<string> Entries(IConfiguration config, string key) =>
        config.GetSection(key).GetChildren().Select(c => (c.Value ?? "").Trim()).Where(v => v.Length > 0);
}
