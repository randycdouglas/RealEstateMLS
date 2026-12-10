using ListingSearch.Web.Common;
using ListingSearch.Web.Data;

namespace ListingSearch.Web.Tenancy;

public enum Resolution { Domain, Query, Default }

/// <summary>
/// The tenant fields pages need, copied out of the entity so nothing holds a tracked row. <see cref="HasSampleSource"/> is decided here, before any page renders,
/// because it drives the banner and the robots meta on every page, including the status-code re-execution of the not-found page.
/// </summary>
public sealed record TenantInfo(
    int Id, string Key, string Name, TenantStatus Status, string ReturnHosts, string? ParentSiteUrl, string? ParentSiteName,
    string? Phone, string? Email, string? Street, string? City, string? State, string? Postal, string? LicenseText,
    BrandInput Brand, string? FontPair, TenantLogo? Logo, bool HasSampleSource, string? ExtraDisclaimer = null,
    IReadOnlyList<string>? OfficeMlsIds = null, string ThemeKey = "classic", TenantLogo? FooterLogo = null, ThemeShape? Shape = null,
    string? IconPath = null, string? TouchIconPath = null);

/// <summary>A logo as the layout needs it: the page-relative source (media route or a preset static file), its intrinsic size and its alt text.</summary>
public sealed record TenantLogo(string Src, int Width, int Height, string Alt);

/// <summary>
/// The outcome of resolution for one request (LS 2.2 step 9), kept in <c>HttpContext.Items</c>.
/// <see cref="Tenant"/> null means no tenant is known (platform page, admin pass-through).
/// </summary>
public sealed record TenantContext(TenantInfo? Tenant, Resolution? ResolvedBy, string? CanonicalOrigin, bool CanonicalCarriesAccount, bool IsPlatformPage)
{
    public const string ItemKey = "ListingSearch.TenantContext";

    public static readonly TenantContext None = new(null, null, null, false, false);
    public static readonly TenantContext PlatformPage = new(null, null, null, false, true);

    /// <summary>Internal links and forms carry account=key only when the tenant was chosen by the query (LS 2.2).</summary>
    public string? AccountKey => Tenant is not null && ResolvedBy == Resolution.Query ? Tenant.Key : null;
}
