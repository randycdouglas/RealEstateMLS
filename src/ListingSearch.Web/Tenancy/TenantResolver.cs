using ListingSearch.Web.Common;
using ListingSearch.Web.Data;
using ListingSearch.Web.Listings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ListingSearch.Web.Tenancy;

public enum ResolveOutcome { Tenant, PlatformPage, Unavailable, NotFound }

public sealed record ResolveResult(ResolveOutcome Outcome, TenantContext? Context = null)
{
    public static readonly ResolveResult NotFound = new(ResolveOutcome.NotFound);
}

/// <summary>Steps 3 to 8 of LS 2.2 (steps 1, 2 and 9 live in the middleware).</summary>
public sealed class TenantResolver(
    IDbContextFactory<SearchDbContext> factory, IOptionsMonitor<TenancyOptions> tenancy, IOptionsMonitor<AdminOptions> admin, IHostEnvironment env)
{
    public bool IsPlatformHost(string host) => tenancy.CurrentValue.Platform.Contains(host);
    public bool IsAdminHost(string host) => admin.CurrentValue.HostList.Contains(host.ToLowerInvariant());

    public async Task<ResolveResult> ResolveAsync(string host, string path, string? accountKey, string requestOrigin, CancellationToken ct = default)
    {
        host = host.Trim().ToLowerInvariant();
        var options = tenancy.CurrentValue;
        var platform = IsPlatformHost(host);
        var adminHost = IsAdminHost(host);
        var devQuery = options.AllowAccountQuery && env.IsDevelopment();
        var key = string.IsNullOrWhiteSpace(accountKey) ? null : accountKey.Trim().ToLowerInvariant();

        await using var db = await factory.CreateUnscopedAsync(ct);

        // 3. A host that belongs to a tenant wins and ignores ?account=. A row naming a platform host is ignored.
        if (!platform)
        {
            var byDomain = await db.TenantDomains.AsNoTracking().Where(d => d.Host == host).Select(d => d.Tenant).FirstOrDefaultAsync(ct);
            if (byDomain is not null) return await ForTenantAsync(db, byDomain, Resolution.Domain, requestOrigin, ct);
        }

        // Development: with no key, fall back to the default tenant (this is what makes https://localhost/ the first tenant's site).
        var resolution = Resolution.Query;
        if (key is null && devQuery && !string.IsNullOrWhiteSpace(options.DefaultAccountKey))
        {
            key = options.DefaultAccountKey.Trim().ToLowerInvariant();
            resolution = Resolution.Default;
        }

        // 4. Platform host: ?account=key selects a tenant; no key is the platform page at "/" and nothing elsewhere.
        if (platform)
        {
            if (key is null) return path == "/" ? new ResolveResult(ResolveOutcome.PlatformPage, TenantContext.PlatformPage) : ResolveResult.NotFound;
            return await ByKeyAsync(db, key, resolution, requestOrigin, ct);
        }

        // 5. A host that is only an admin host serves nothing public (the "/" redirect to /admin arrives with L10).
        if (adminHost) return ResolveResult.NotFound;

        // 6. Development: ?account= (or the default) works on any host.
        if (devQuery && key is not null) return await ByKeyAsync(db, key, resolution, requestOrigin, ct);

        // 8. Any other host.
        return ResolveResult.NotFound;
    }

    private async Task<ResolveResult> ByKeyAsync(SearchDbContext db, string key, Resolution resolution, string requestOrigin, CancellationToken ct)
    {
        var tenant = await db.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.Key == key, ct);
        return tenant is null ? ResolveResult.NotFound : await ForTenantAsync(db, tenant, resolution, requestOrigin, ct);
    }

    /// <summary>Step 7: Active serves; Suspended is 503; Draft (preview arrives with L11), Closed and unknown are 404.</summary>
    private async Task<ResolveResult> ForTenantAsync(SearchDbContext db, Tenant tenant, Resolution resolution, string requestOrigin, CancellationToken ct)
    {
        if (tenant.Status == TenantStatus.Suspended) return new ResolveResult(ResolveOutcome.Unavailable);
        if (tenant.Status != TenantStatus.Active) return ResolveResult.NotFound;

        var primary = await db.TenantDomains.AsNoTracking().Where(d => d.TenantId == tenant.Id && d.IsPrimary).Select(d => d.Host).FirstOrDefaultAsync(ct);
        if (primary is not null && IsPlatformHost(primary)) primary = null;

        // Canonical origin: the primary domain; else (development) the request's own origin; else the first platform host with account=key.
        string? origin; var carriesAccount = false;
        if (primary is not null) origin = "https://" + primary;
        else
        {
            carriesAccount = true;
            var firstPlatform = tenancy.CurrentValue.Platform.FirstOrDefault();
            origin = env.IsDevelopment() || firstPlatform is null ? requestOrigin : "https://" + firstPlatform;
        }

        var preset = TenantThemes.Find(tenant.Key, tenant.ThemeKey);
        var alt = tenant.LogoAlt ?? tenant.Name;
        TenantLogo? logo;
        if (preset is not null) logo = new TenantLogo(preset.Header.Path, preset.Header.Width, preset.Header.Height, alt);
        else logo = tenant.LogoMediaId is { } mediaId
            ? await db.MediaFiles.AsNoTracking().Where(m => m.Id == mediaId).Select(m => new TenantLogo("/media/" + m.FileName, m.Width, m.Height, alt)).FirstOrDefaultAsync(ct)
            : null;
        var hasSample = await db.TenantSources.AsNoTracking().AnyAsync(ts => ts.TenantId == tenant.Id && ts.Source.Enabled && ts.Source.IsSample, ct);
        var brand = preset?.Brand ?? new BrandInput(tenant.BrandBackground, tenant.BrandText, tenant.BrandPrimary, tenant.BrandHeader, tenant.BrandFooter,
            tenant.BrandSurfaceAlt, tenant.BrandHeading, tenant.BrandMuted, tenant.BrandBorder);
        var info = new TenantInfo(tenant.Id, tenant.Key, tenant.Name, tenant.Status, tenant.ReturnHosts, tenant.ParentSiteUrl, tenant.ParentSiteName,
            tenant.Phone, tenant.Email, tenant.Street, tenant.City, tenant.State, tenant.Postal, tenant.LicenseText, brand, preset?.FontPair ?? tenant.FontPair, logo, hasSample, tenant.ExtraDisclaimer,
            OfficeIds.Parse(tenant.OfficeMlsIds), preset?.Key ?? TenantThemes.Classic,
            preset is null ? null : new TenantLogo(preset.Footer.Path, preset.Footer.Width, preset.Footer.Height, alt), preset?.Shape, preset?.IconPath, preset?.TouchIconPath);
        return new ResolveResult(ResolveOutcome.Tenant, new TenantContext(info, resolution, origin, carriesAccount, false));
    }
}
