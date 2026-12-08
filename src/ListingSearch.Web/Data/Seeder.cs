using ListingSearch.Web.Common;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace ListingSearch.Web.Data;

/// <summary>
/// Insert-missing-only seeding, every environment, every start (LS 2.4). Keyed rows (tenants) are inserted when their key is absent and never touched again.
/// Seed sets are recorded in <see cref="SeedSet"/> so rows an administrator may later delete do not come back. One transaction per run.
/// A brand set is the one place the seeder writes to an existing row: it sets the branding columns of its tenant, once.
/// </summary>
public sealed class Seeder(IDbContextFactory<SearchDbContext> factory, IConfiguration config, TimeProvider time, MediaStore media, IHostEnvironment env, ILogger<Seeder> log)
{
    public const string BeautifulDayKey = "beautifulday";
    public const string DemoKey = "demo";
    public const string BeautifulDayDomainsSet = "beautifulday-domains-1";
    public const string BeautifulDayBrandSet = "beautifulday-brand-1";
    public const string DemoBrandSet = "demo-brand-1";
    public const string SampleSourceCode = "sample-houma";
    public const string BeautifulDaySourcesSet = "beautifulday-sources-1";
    public const string DemoSourcesSet = "demo-sources-1";

    /// <summary>The logo file kept in this repository, relative to the content root.</summary>
    public const string BeautifulDayLogoPath = "Data/Seed/tenants/beautifulday/logo.webp";
    /// <summary>Pixel size of that file, read from its WebP header once and recorded here (a test re-reads the file and checks).</summary>
    public const int BeautifulDayLogoWidth = 2000, BeautifulDayLogoHeight = 990;

    public async Task RunAsync(CancellationToken ct = default)
    {
        try
        {
            await RunOnceAsync(ct);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            // A second instance starting at the same moment inserted the same rows first.
            log.LogWarning("Seeding hit a unique-key conflict and was skipped for this start (another instance seeded first).");
        }
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        await using var db = await factory.CreateUnscopedAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        await EnsureTenantAsync(db, new Tenant
        {
            Key = BeautifulDayKey,
            Name = "Beautiful Day Realty",
            Status = TenantStatus.Active,
            ParentSiteName = "Beautiful Day Realty",
            ParentSiteUrl = "https://www.beautifuldayrealty.com",
            ReturnHosts = "beautifuldayrealty.com"
        }, ct);

        var demo = config.GetValue<bool>("Seed:DemoTenant");
        if (demo) await EnsureTenantAsync(db, new Tenant { Key = DemoKey, Name = "Demo Realty", Status = TenantStatus.Active }, ct);
        if (!await db.ListingSources.AnyAsync(s => s.Code == SampleSourceCode, ct))
            db.ListingSources.Add(new ListingSource
            {
                Code = SampleSourceCode, Name = "Sample listings", ProviderKind = ListingProviderKind.Sample, IsSample = true, Enabled = true,
                SyncIntervalMinutes = 60, MediaMode = MediaMode.LocalFile, DisplayableStatuses = "Active,Pending", MaxDataAgeHours = null, MaxResultsPerSearch = 500
            });
        await db.SaveChangesAsync(ct);

        await ApplyDomainsSetAsync(db, ct);
        await ApplyBeautifulDayBrandSetAsync(db, ct);
        if (demo) await ApplyDemoBrandSetAsync(db, ct);
        await ApplySourcesSetAsync(db, BeautifulDaySourcesSet, BeautifulDayKey, ct);
        if (demo) await ApplySourcesSetAsync(db, DemoSourcesSet, DemoKey, ct);

        await tx.CommitAsync(ct);
    }

    private static async Task EnsureTenantAsync(SearchDbContext db, Tenant tenant, CancellationToken ct)
    {
        if (!await db.Tenants.AnyAsync(t => t.Key == tenant.Key, ct)) db.Tenants.Add(tenant);
    }

    /// <summary>True when the set has not been applied; the marker is added here and saved together with the set's rows.</summary>
    private async Task<bool> BeginSetAsync(SearchDbContext db, string name, CancellationToken ct)
    {
        if (await db.SeedSets.AnyAsync(s => s.Name == name, ct)) return false;
        db.SeedSets.Add(new SeedSet { Name = name, AppliedUtc = time.GetUtcNow().UtcDateTime });
        return true;
    }

    private async Task ApplyDomainsSetAsync(SearchDbContext db, CancellationToken ct)
    {
        // Recorded only when the list is non-empty, so development (no list) never consumes the set.
        var hosts = (config.GetSection("Seed:TenantDomains:" + BeautifulDayKey).Get<string[]>() ?? [])
            .Select(h => h?.Trim().ToLowerInvariant()).Where(h => !string.IsNullOrEmpty(h)).Distinct().ToList();
        if (hosts.Count == 0) return;
        if (!await BeginSetAsync(db, BeautifulDayDomainsSet, ct)) return;

        var tenantId = await db.Tenants.Where(t => t.Key == BeautifulDayKey).Select(t => t.Id).FirstAsync(ct);
        for (var i = 0; i < hosts.Count; i++)
            db.TenantDomains.Add(new TenantDomain { TenantId = tenantId, Host = hosts[i]!, IsPrimary = i == 0 });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The first tenant's values reproduce the brokerage site's approved look (LS section 9).</summary>
    private async Task ApplyBeautifulDayBrandSetAsync(SearchDbContext db, CancellationToken ct)
    {
        if (!await BeginSetAsync(db, BeautifulDayBrandSet, ct)) return;
        var tenant = await db.Tenants.FirstAsync(t => t.Key == BeautifulDayKey, ct);
        tenant.BrandBackground = "#F8F5EF";
        tenant.BrandText = "#292929";
        tenant.BrandPrimary = "#000000";
        tenant.BrandHeader = "#000000";
        tenant.BrandFooter = "#000000";
        tenant.BrandSurfaceAlt = "#D6CEC3";
        tenant.BrandHeading = "#171717";
        tenant.BrandMuted = "#57534E";
        tenant.BrandBorder = "#807970";
        tenant.FontPair = "cormorant-dm-sans";
        tenant.LogoAlt = "Beautiful Day Realty";

        var logo = await File.ReadAllBytesAsync(Path.Combine(env.ContentRootPath, BeautifulDayLogoPath), ct);
        tenant.LogoMedia = await media.StoreAsync(db, logo, "image/webp", BeautifulDayLogoWidth, BeautifulDayLogoHeight, tenant.Id, ct);
        await db.SaveChangesAsync(ct);
    }

    private async Task ApplyDemoBrandSetAsync(SearchDbContext db, CancellationToken ct)
    {
        if (!await BeginSetAsync(db, DemoBrandSet, ct)) return;
        var tenant = await db.Tenants.FirstAsync(t => t.Key == DemoKey, ct);
        tenant.BrandBackground = "#FFFFFF";
        tenant.BrandText = "#1F2933";
        tenant.BrandPrimary = "#0B5CAD";
        tenant.BrandHeader = "#0B5CAD";
        tenant.BrandFooter = "#1F2933";
        tenant.FontPair = "system";
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Subscribes a tenant to the sample source, once.</summary>
    private async Task ApplySourcesSetAsync(SearchDbContext db, string set, string tenantKey, CancellationToken ct)
    {
        if (!await BeginSetAsync(db, set, ct)) return;
        var tenantId = await db.Tenants.Where(t => t.Key == tenantKey).Select(t => t.Id).FirstAsync(ct);
        var sourceId = await db.ListingSources.Where(s => s.Code == SampleSourceCode).Select(s => s.Id).FirstAsync(ct);
        db.TenantSources.Add(new TenantSource { TenantId = tenantId, SourceId = sourceId, Priority = 0 });
        await db.SaveChangesAsync(ct);
    }

    private static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is SqlException { Number: 2601 or 2627 };
}
