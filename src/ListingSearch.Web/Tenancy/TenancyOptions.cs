namespace ListingSearch.Web.Tenancy;

public sealed class TenancyOptions
{
    /// <summary>Hosts that serve any active tenant through ?account=key. With no key, "/" on such a host is the platform page.</summary>
    public string[] PlatformHosts { get; set; } = [];
    /// <summary>Development only: allow ?account= on any host.</summary>
    public bool AllowAccountQuery { get; set; }
    /// <summary>Development only: the tenant served when no key is given.</summary>
    public string? DefaultAccountKey { get; set; }

    public IReadOnlyList<string> Platform => Clean(PlatformHosts);
    internal static IReadOnlyList<string> Clean(IEnumerable<string?> hosts) =>
        hosts.Where(h => !string.IsNullOrWhiteSpace(h)).Select(h => h!.Trim().ToLowerInvariant()).ToList();
}

public sealed class AdminOptions
{
    /// <summary>Hosts that serve /admin and /account. Any other host answers 404 for those paths.</summary>
    public string[] Hosts { get; set; } = [];

    public IReadOnlyList<string> HostList => TenancyOptions.Clean(Hosts);
}
