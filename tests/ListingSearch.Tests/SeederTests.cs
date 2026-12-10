using ListingSearch.Web.Common;
using ListingSearch.Web.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace ListingSearch.Tests;

public class SeederTests : IDisposable
{
    private readonly TestDb _db = new();
    private readonly string _mediaPath = Path.Combine(Path.GetTempPath(), "ls-media-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        _db.Dispose();
        if (Directory.Exists(_mediaPath)) Directory.Delete(_mediaPath, true);
    }

    private Seeder Seeder(params (string Key, string? Value)[] settings)
    {
        var values = settings.ToDictionary(s => s.Key, s => s.Value);
        values["Media:Path"] = _mediaPath;
        var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var env = new TestEnvironment();
        return new Seeder(_db, config, TimeProvider.System, new MediaStore(config, env, _db), env, NullLogger<Seeder>.Instance);
    }

    private async Task<(int Tenants, int Domains, int Sets)> Counts()
    {
        await using var db = _db.CreateDbContext();
        return (await db.Tenants.CountAsync(), await db.TenantDomains.CountAsync(), await db.SeedSets.CountAsync());
    }

    [Fact]
    public async Task Running_twice_changes_nothing()
    {
        var seeder = Seeder(("Seed:DemoTenant", "true"), ("Seed:TenantDomains:beautifulday:0", "search.example.test"));
        await seeder.RunAsync();
        var first = await Counts();
        await seeder.RunAsync();
        Assert.Equal(first, await Counts());
        Assert.Equal((2, 1, 8), first);   // two tenants, one domain, eight seed sets (domains, two brand sets, the sample compliance set, the roam area set, the roam refetch set, two source sets)
    }

    [Fact]
    public async Task The_seeded_tenant_has_the_documented_values_and_blank_contact_fields()
    {
        await Seeder().RunAsync();
        await using var db = _db.CreateDbContext();
        var t = await db.Tenants.SingleAsync(x => x.Key == "beautifulday");
        Assert.Equal("Beautiful Day Realty", t.Name);
        Assert.Equal(TenantStatus.Active, t.Status);
        Assert.Equal("Beautiful Day Realty", t.ParentSiteName);
        Assert.Equal("https://www.beautifuldayrealty.com", t.ParentSiteUrl);
        Assert.Equal("beautifuldayrealty.com", t.ReturnHosts);
        Assert.All(new[] { t.Phone, t.Email, t.Street, t.City, t.State, t.Postal, t.LicenseText }, Assert.Null);
    }

    [Fact]
    public async Task An_edited_tenant_name_survives_a_further_run()
    {
        await Seeder().RunAsync();
        await using (var db = _db.CreateDbContext())
        {
            (await db.Tenants.SingleAsync(x => x.Key == "beautifulday")).Name = "Edited Name";
            await db.SaveChangesAsync();
        }
        await Seeder().RunAsync();
        await using var check = _db.CreateDbContext();
        Assert.Equal("Edited Name", (await check.Tenants.SingleAsync(x => x.Key == "beautifulday")).Name);
    }

    [Fact]
    public async Task The_domain_set_is_applied_once_and_a_deleted_domain_does_not_come_back()
    {
        var seeder = Seeder(("Seed:TenantDomains:beautifulday:0", "search.example.test"), ("Seed:TenantDomains:beautifulday:1", "second.example.test"));
        await seeder.RunAsync();
        await using (var db = _db.CreateDbContext())
        {
            var domains = await db.TenantDomains.OrderBy(d => d.Id).ToListAsync();
            Assert.Equal(["search.example.test", "second.example.test"], domains.Select(d => d.Host));
            Assert.Equal([true, false], domains.Select(d => d.IsPrimary));
            db.TenantDomains.RemoveRange(domains);
            await db.SaveChangesAsync();
        }
        await seeder.RunAsync();
        Assert.Equal(0, (await Counts()).Domains);
    }

    [Fact]
    public async Task Without_a_domain_list_no_domain_set_is_recorded()
    {
        await Seeder().RunAsync();
        await using var db = _db.CreateDbContext();
        Assert.False(await db.SeedSets.AnyAsync(s => s.Name == "beautifulday-domains-1"));
        Assert.Equal(0, await db.TenantDomains.CountAsync());
    }

    [Fact]
    public async Task Demo_exists_only_when_the_setting_is_true()
    {
        await Seeder().RunAsync();
        await using (var db = _db.CreateDbContext()) Assert.False(await db.Tenants.AnyAsync(t => t.Key == "demo"));
        await Seeder(("Seed:DemoTenant", "true")).RunAsync();
        await using var check = _db.CreateDbContext();
        var demo = await check.Tenants.SingleAsync(t => t.Key == "demo");
        Assert.Equal("Demo Realty", demo.Name);
        Assert.Equal(TenantStatus.Active, demo.Status);
    }

    [Fact]
    public async Task A_context_with_no_scope_sees_no_tenant_domains()
    {
        await Seeder(("Seed:TenantDomains:beautifulday:0", "search.example.test")).RunAsync();
        await using var none = new SearchDbContext(new DbContextOptionsBuilder<SearchDbContext>().UseSqlServer(TestDb.ConnectionStringFor(_db.Name)).Options);
        Assert.Equal(0, await none.TenantDomains.CountAsync());
        var tenantId = await _db.CreateDbContext().Tenants.Where(t => t.Key == "beautifulday").Select(t => t.Id).SingleAsync();
        none.Scope = TenantScope.ForTenant(tenantId);
        Assert.Equal(1, await none.TenantDomains.CountAsync());
        none.Scope = TenantScope.ForTenant(tenantId + 1000);
        Assert.Equal(0, await none.TenantDomains.CountAsync());
    }

    [Fact]
    public async Task The_sample_source_is_seeded_once_and_linked_to_both_tenants()
    {
        var seeder = Seeder(("Seed:DemoTenant", "true"));
        await seeder.RunAsync();
        await seeder.RunAsync();
        await using var db = _db.CreateDbContext();
        var source = await db.ListingSources.SingleAsync(s => s.Code == "sample-houma");
        Assert.Equal(("sample-houma", "Sample listings", true, true, 60), (source.Code, source.Name, source.IsSample, source.Enabled, source.SyncIntervalMinutes));
        Assert.Equal("Active,Pending", source.DisplayableStatuses);
        Assert.Equal(2, await db.TenantSources.IgnoreQueryFilters().CountAsync());
        Assert.True(await db.SeedSets.AnyAsync(s => s.Name == "beautifulday-sources-1"));
        Assert.True(await db.SeedSets.AnyAsync(s => s.Name == "demo-sources-1"));
    }

    [Fact]
    public async Task Removing_a_tenant_source_link_is_not_undone_by_the_next_start()
    {
        var seeder = Seeder();
        await seeder.RunAsync();
        await using (var db = _db.CreateDbContext())
            await db.TenantSources.IgnoreQueryFilters().ExecuteDeleteAsync();
        await seeder.RunAsync();
        await using var check = _db.CreateDbContext();
        Assert.Equal(0, await check.TenantSources.IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public async Task The_sample_source_gets_a_plain_sample_disclaimer_once_and_an_edit_survives()
    {
        var seeder = Seeder();
        await seeder.RunAsync();
        await using (var db = _db.CreateDbContext())
        {
            var source = await db.ListingSources.SingleAsync(s => s.Code == "sample-houma");
            Assert.Contains("sample data", source.DisclaimerText);
            Assert.Contains("not real listings", source.DisclaimerText);
            Assert.Null(source.MaxDataAgeHours);
            Assert.Equal((true, AttributionLevel.Office, AttributionLevel.OfficeAndAgent), (source.ShowLastUpdated, source.AttributionOnResults, source.AttributionOnDetail));
            source.DisclaimerText = "Edited by an administrator.";
            await db.SaveChangesAsync();
        }
        await seeder.RunAsync();
        await using var check = _db.CreateDbContext();
        Assert.Equal("Edited by an administrator.", (await check.ListingSources.SingleAsync(s => s.Code == "sample-houma")).DisclaimerText);
        Assert.True(await check.SeedSets.AnyAsync(s => s.Name == "sample-houma-compliance-1"));
    }

    [Fact]
    public async Task A_source_seeded_before_L5_gains_the_disclaimer_only_where_it_is_still_blank()
    {
        // The state of a production database after the migration: the set is not recorded and the new columns are blank.
        await Seeder().RunAsync();
        await using (var db = _db.CreateDbContext())
        {
            await db.SeedSets.Where(s => s.Name == "sample-houma-compliance-1").ExecuteDeleteAsync();
            await db.ListingSources.Where(x => x.Code == "sample-houma").ExecuteUpdateAsync(s => s.SetProperty(x => x.DisclaimerText, "Written by an administrator.").SetProperty(x => x.ShowLastUpdated, false));
        }
        await Seeder().RunAsync();
        await using var check = _db.CreateDbContext();
        var source = await check.ListingSources.SingleAsync(s => s.Code == "sample-houma");
        Assert.Equal(("Written by an administrator.", false), (source.DisclaimerText, source.ShowLastUpdated));
        Assert.True(await check.SeedSets.AnyAsync(s => s.Name == "sample-houma-compliance-1"));
    }

    // ---- Listing area (L10-A) ----

    [Fact]
    public async Task A_new_roam_row_starts_with_the_four_local_parishes()
    {
        await Seeder().RunAsync();
        await using var db = _db.CreateDbContext();
        var roam = await db.ListingSources.SingleAsync(s => s.Code == "roam");
        Assert.Equal("Assumption,Lafourche,St. Mary,Terrebonne", roam.CountyOrParishFilter);
        Assert.Equal(ListingSearch.Web.Data.Seeder.LocalParishes, roam.CountyOrParishFilter);
        Assert.Null(roam.SyncedCountyOrParishFilter);
        Assert.True(await db.SeedSets.AnyAsync(s => s.Name == "roam-area-1"));
    }

    [Fact]
    public async Task A_blank_existing_roam_row_gets_the_parishes_once_and_a_later_null_stays_null()
    {
        await Seeder().RunAsync();
        // The state of a production row that predates L10-A: the set is not recorded and the column is blank.
        await using (var db = _db.CreateDbContext())
        {
            await db.SeedSets.Where(s => s.Name == "roam-area-1").ExecuteDeleteAsync();
            await db.ListingSources.Where(x => x.Code == "roam").ExecuteUpdateAsync(s => s.SetProperty(x => x.CountyOrParishFilter, (string?)null));
        }
        await Seeder().RunAsync();
        await using (var db = _db.CreateDbContext())
            Assert.Equal(ListingSearch.Web.Data.Seeder.LocalParishes, (await db.ListingSources.SingleAsync(s => s.Code == "roam")).CountyOrParishFilter);

        // The owner chooses everywhere; the next start leaves it.
        await using (var db = _db.CreateDbContext())
            await db.ListingSources.Where(x => x.Code == "roam").ExecuteUpdateAsync(s => s.SetProperty(x => x.CountyOrParishFilter, (string?)null));
        await Seeder().RunAsync();
        await using var check = _db.CreateDbContext();
        Assert.Null((await check.ListingSources.SingleAsync(s => s.Code == "roam")).CountyOrParishFilter);
    }

    // ---- Lease frequency refetch (L10-R) ----

    [Fact]
    public async Task The_roam_refetch_clears_the_cursor_once_and_records_the_marker()
    {
        await Seeder().RunAsync();
        await using (var db = _db.CreateDbContext())
        {
            // The state of a production database after the migration: the marker is not recorded and the source has synced.
            await db.SeedSets.Where(s => s.Name == "roam-refetch-1").ExecuteDeleteAsync();
            await db.ListingSources.Where(x => x.Code == "roam").ExecuteUpdateAsync(s => s.SetProperty(x => x.ModificationCursorUtc, new DateTime(2026, 12, 9, 0, 0, 0, DateTimeKind.Utc)));
        }
        await Seeder().RunAsync();
        await using (var db = _db.CreateDbContext())
        {
            Assert.Null((await db.ListingSources.SingleAsync(s => s.Code == "roam")).ModificationCursorUtc);
            Assert.True(await db.SeedSets.AnyAsync(s => s.Name == "roam-refetch-1"));
            // A later pass sets the cursor again; the next start must not clear it.
            await db.ListingSources.Where(x => x.Code == "roam").ExecuteUpdateAsync(s => s.SetProperty(x => x.ModificationCursorUtc, new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc)));
        }
        await Seeder().RunAsync();
        await using var check = _db.CreateDbContext();
        Assert.NotNull((await check.ListingSources.SingleAsync(s => s.Code == "roam")).ModificationCursorUtc);
    }
}
