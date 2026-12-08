using System.Text;

namespace ListingSearch.Web.Tenancy;

/// <summary>The request's tenant, read from <c>HttpContext.Items</c> (set by <see cref="TenantMiddleware"/>).</summary>
public sealed class TenantAccessor(IHttpContextAccessor http)
{
    public TenantContext? Current => http.HttpContext?.Items[TenantContext.ItemKey] as TenantContext;
}

/// <summary>
/// The only place internal hrefs are built (LS 2.2): every link and form carries account=key when the tenant was chosen by query, and none otherwise.
/// No Razor file concatenates URLs.
/// </summary>
public sealed class TenantUrls(TenantAccessor accessor)
{
    private TenantContext? Ctx => accessor.Current;

    /// <summary>The account key to put in a hidden form field, or null when none belongs there.</summary>
    public string? AccountKey => Ctx?.AccountKey;

    public string Home() => Path("/");

    /// <summary>A stored media file. Media names are random and tenant-independent (/media answers on any host), so no account key is added.</summary>
    public string Media(string fileName) => "/media/" + fileName;

    /// <summary>A root-relative internal link. <paramref name="query"/> values are percent-encoded; empty values are dropped.</summary>
    public string Path(string path, IEnumerable<KeyValuePair<string, string?>>? query = null) => Build(path, query, AccountKey);

    /// <summary>The canonical absolute URL of a path on the tenant's canonical origin (account=key when the origin is not the tenant's own domain).</summary>
    public string Canonical(string path, IEnumerable<KeyValuePair<string, string?>>? query = null)
    {
        var c = Ctx;
        var relative = Build(path, query, c is { CanonicalCarriesAccount: true, Tenant: not null } ? c.Tenant.Key : null);
        return (c?.CanonicalOrigin ?? "") + relative;
    }

    private static string Build(string path, IEnumerable<KeyValuePair<string, string?>>? query, string? account)
    {
        var sb = new StringBuilder(path);
        var first = true;
        void Add(string name, string? value)
        {
            if (string.IsNullOrEmpty(value)) return;
            sb.Append(first ? '?' : '&').Append(name).Append('=').Append(Uri.EscapeDataString(value));
            first = false;
        }
        if (query is not null) foreach (var (name, value) in query) Add(name, value);
        Add("account", account);
        return sb.ToString();
    }
}
