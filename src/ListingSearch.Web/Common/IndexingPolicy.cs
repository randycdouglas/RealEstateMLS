using ListingSearch.Web.Tenancy;

namespace ListingSearch.Web.Common;

/// <summary>
/// Whether a response may be indexed by search engines (LS 8.1). Slice L3 starts it as a closed door: nothing is indexable. Slice D1 adds the real conditions
/// (production, launch approved, the tenant's primary host, no sample source) and the header and robots.txt that go with them.
/// </summary>
public sealed class IndexingPolicy
{
    public bool IsIndexable(TenantContext? tenant) => false;
}
