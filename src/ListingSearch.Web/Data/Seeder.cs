using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace ListingSearch.Web.Data;

/// <summary>
/// Insert-missing-only seeding, every environment, every start (LS 2.4). Keyed rows (tenants) are inserted when their key is absent and never touched again.
/// Seed sets are recorded in <see cref="SeedSet"/> so rows an administrator may later delete do not come back. One transaction per run.
/// </summary>
public sealed class Seeder(IDbContextFactory<SearchDbContext> factory, IConfiguration config, TimeProvider time, ILogger<Seeder> log)
{
    public const string BeautifulDayKey = "beautifulday";
    public const string DemoKey = "demo";
    public const string BeautifulDayDomainsSet = "beautifulday-domains-1";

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

        if (config.GetValue<bool>("Seed:DemoTenant"))
        {
            await EnsureTenantAsync(db, new Tenant { Key = DemoKey, Name = "Demo Realty", Status = TenantStatus.Active }, ct);
        }
        await db.SaveChangesAsync(ct);

        await ApplyDomainsSetAsync(db, ct);

        await tx.CommitAsync(ct);
    }

    private static async Task EnsureTenantAsync(SearchDbContext db, Tenant tenant, CancellationToken ct)
    {
        if (!await db.Tenants.AnyAsync(t => t.Key == tenant.Key, ct)) db.Tenants.Add(tenant);
    }

    /// <summary>True when the set has not been applied; the caller adds its rows and the marker is added here, saved together by the caller.</summary>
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

    private static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is SqlException { Number: 2601 or 2627 };
}
