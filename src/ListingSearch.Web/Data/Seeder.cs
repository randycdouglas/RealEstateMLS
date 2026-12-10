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
    public const string RoamSourceCode = "roam";
    public const string BeautifulDaySourcesSet = "beautifulday-sources-1";
    public const string DemoSourcesSet = "demo-sources-1";
    public const string SampleComplianceSet = "sample-houma-compliance-1";
    public const string BeautifulDayContactSet = "beautifulday-contact-1";
    public const string RoamAreaSet = "roam-area-1";
    /// <summary>Marks the one-time refetch that fills <c>Listing.LeaseAmountFrequency</c> for rows stored before L10-R.</summary>
    public const string RoamRefetchSet = "roam-refetch-1";
    /// <summary>The listing area a new ROAM source starts with: the four parishes the brokerage serves (L10-A). The owner changes it in the BDR admin.</summary>
    public const string LocalParishes = "Assumption,Lafourche,St. Mary,Terrebonne";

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
        // The ROAM MLS feed (LS 5.5), seeded DISABLED and subscribed by no tenant. Its compliance profile follows ROAM MLS Rules v2.2.2 section 18 (docs/ROAM_IDX_RULES.md).
        // The disclaimer carries the three points of 18.3.8; ROAM may require more wording (checklist), which is edited in admin (L10) before the source is enabled.
        if (!await db.ListingSources.AnyAsync(s => s.Code == RoamSourceCode, ct))
            db.ListingSources.Add(new ListingSource
            {
                Code = RoamSourceCode, Name = "ROAM MLS", ProviderKind = ListingProviderKind.ResoWebApi, IsSample = false, Enabled = false,
                SyncIntervalMinutes = 60, MediaMode = MediaMode.RemoteUrl,
                DisplayableStatuses = "Active,Pending",       // 18.3.12: never Expired, Canceled, Hold or Withdrawn
                MaxDataAgeHours = 12,                          // 18.2.5: refresh at least every 12 hours
                MaxResultsPerSearch = 500,                     // 18.3.9: never capped below 500
                CountyOrParishFilter = LocalParishes,
                MlsDisplayName = "ROAM MLS", ShowLastUpdated = true,
                AttributionOnResults = AttributionLevel.OfficeAndAgent, AttributionOnDetail = AttributionLevel.OfficeAgentAndPhone,   // 18.2.12, 18.3.4
                ShowSourceOnListings = true,                   // 18.3.7
                RequireBrokerageNameOnEveryPage = true,        // 18.2.7
                ShowFairHousingMark = true,
                DisclaimerText = "IDX information is provided exclusively for consumers' personal, non-commercial use and may not be used for any purpose other than to identify prospective properties consumers may be interested in purchasing.\nInformation is deemed reliable but is not guaranteed accurate by {MlsName}."
            });
        await db.SaveChangesAsync(ct);

        await ApplyDomainsSetAsync(db, ct);
        await ApplyBeautifulDayBrandSetAsync(db, ct);
        if (demo) await ApplyDemoBrandSetAsync(db, ct);
        await ApplySampleComplianceSetAsync(db, ct);
        await ApplyRoamAreaSetAsync(db, ct);
        await ApplyRoamRefetchSetAsync(db, ct);
        await ApplyContactSetAsync(db, ct);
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

    /// <summary>
    /// The sample source's plainly worded disclaimer and display rules (LS 8; L5). A versioned set that applies only where the stored value is still blank,
    /// so a production source seeded before L5 gains them once and an administrator's edit is never overwritten.
    /// </summary>
    private async Task ApplySampleComplianceSetAsync(SearchDbContext db, CancellationToken ct)
    {
        if (!await BeginSetAsync(db, SampleComplianceSet, ct)) return;
        var source = await db.ListingSources.FirstOrDefaultAsync(s => s.Code == SampleSourceCode, ct);
        if (source is not null && string.IsNullOrWhiteSpace(source.DisclaimerText))
        {
            source.DisclaimerText = "{MlsName} are sample data for demonstration only. They are not real listings, none of them is for sale, and the addresses, offices and photos are fictional. Shown by {BrokerageName}, {Year}.";
            source.ShowLastUpdated = true;
            source.AttributionOnResults = AttributionLevel.Office;
            source.AttributionOnDetail = AttributionLevel.OfficeAndAgent;
            source.ShowListingIdLabel = "Listing #";
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The ROAM source's default listing area, once: set only where the filter is still blank, so an owner's later choice (even "everywhere") is never overwritten.</summary>
    private async Task ApplyRoamAreaSetAsync(SearchDbContext db, CancellationToken ct)
    {
        if (!await BeginSetAsync(db, RoamAreaSet, ct)) return;
        var source = await db.ListingSources.FirstOrDefaultAsync(s => s.Code == RoamSourceCode, ct);
        if (source is not null && string.IsNullOrWhiteSpace(source.CountyOrParishFilter)) source.CountyOrParishFilter = LocalParishes;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Once: clears the ROAM source's modification cursor so the next pass loads the whole set again and records the lease frequency of listings stored before L10-R
    /// (the sync skips a record only when both its timestamp and its frequency are unchanged). The marker is recorded whether or not the source exists.
    /// </summary>
    private async Task ApplyRoamRefetchSetAsync(SearchDbContext db, CancellationToken ct)
    {
        if (!await BeginSetAsync(db, RoamRefetchSet, ct)) return;
        var source = await db.ListingSources.FirstOrDefaultAsync(s => s.Code == RoamSourceCode, ct);
        if (source is not null) source.ModificationCursorUtc = null;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The brokerage office phone and email for the footer, from <c>Seed:TenantContact:beautifulday:Phone</c> and <c>:Email</c>. Recorded only when at least one is non-blank; fills only columns still blank.</summary>
    private async Task ApplyContactSetAsync(SearchDbContext db, CancellationToken ct)
    {
        var phone = (config["Seed:TenantContact:" + BeautifulDayKey + ":Phone"] ?? "").Trim();
        var email = (config["Seed:TenantContact:" + BeautifulDayKey + ":Email"] ?? "").Trim();
        if (phone.Length == 0 && email.Length == 0) return;
        if (!await BeginSetAsync(db, BeautifulDayContactSet, ct)) return;
        var tenant = await db.Tenants.FirstAsync(t => t.Key == BeautifulDayKey, ct);
        if (phone.Length > 0 && string.IsNullOrWhiteSpace(tenant.Phone)) tenant.Phone = phone;
        if (email.Length > 0 && string.IsNullOrWhiteSpace(tenant.Email)) tenant.Email = email;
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
