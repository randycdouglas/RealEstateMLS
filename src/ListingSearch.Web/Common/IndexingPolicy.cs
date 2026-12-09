using ListingSearch.Web.Tenancy;

namespace ListingSearch.Web.Common;

/// <summary>
/// Whether a response may be indexed by search engines (LS 8.1). Indexable only when all four hold: Production; <c>Indexing:LaunchApproved</c> true;
/// a tenant is resolved and the request host is that tenant's primary domain; none of the tenant's sources is a sample. Read per call, so the answer
/// always reflects current configuration.
/// </summary>
public sealed class IndexingPolicy(IHostEnvironment env, IConfiguration config)
{
    public bool LaunchApproved => config.GetValue<bool>("Indexing:LaunchApproved");

    public bool IsIndexable(TenantContext? context, string? requestHost)
    {
        if (!env.IsProduction() || !LaunchApproved) return false;
        if (context?.Tenant is not { } tenant || tenant.HasSampleSource) return false;
        // Only a tenant resolved by its own domain has a primary host to compare; a platform host or admin host never matches it.
        if (context.ResolvedBy != Resolution.Domain || context.CanonicalCarriesAccount) return false;
        if (string.IsNullOrEmpty(requestHost) || !Uri.TryCreate(context.CanonicalOrigin, UriKind.Absolute, out var origin)) return false;
        return string.Equals(origin.Host, requestHost, StringComparison.OrdinalIgnoreCase);
    }

    public bool IsIndexable(HttpContext? http) =>
        http is not null && IsIndexable(http.Items[TenantContext.ItemKey] as TenantContext, http.Request.Host.Host);
}
