using System.Net;
using ListingSearch.Web.Data;
using ListingSearch.Web.Listings;
using ListingSearch.Web.Listings.Reso;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace ListingSearch.Tests;

/// <summary>The feed switch-over (L10-S): state machine, idempotence, rollback. Offline: the feed is the fake handler and the tokens are fake.</summary>
public sealed class SourceCutoverTests : IDisposable
{
    private readonly TestDb _db = new();
    private readonly FakeFeedHandler _feed = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 10, 15, 0, 0, TimeSpan.Zero));
    private readonly CapturingLogger<SourceCutover> _log = new();
    private readonly ConfigurationRoot _config;

    public SourceCutoverTests()
    {
        using var db = _db.CreateDbContext();
        var sample = new ListingSource { Code = "sample-houma", Name = "Sample listings", ProviderKind = ListingProviderKind.Sample, IsSample = true, MediaMode = MediaMode.LocalFile, DisplayableStatuses = "Active,Pending" };
        var roam = new ListingSource { Code = "roam", Name = "ROAM MLS", ProviderKind = ListingProviderKind.ResoWebApi, Enabled = false, MediaMode = MediaMode.RemoteUrl, DisplayableStatuses = "Active,Pending" };
        var tenant = new Tenant { Key = "beautifulday", Name = "Beautiful Day Realty", Status = TenantStatus.Active };
        var demo = new Tenant { Key = "demo", Name = "Demo Realty", Status = TenantStatus.Active };
        db.AddRange(sample, roam, tenant, demo);
        db.SaveChanges();
        db.TenantSources.AddRange(new TenantSource { TenantId = tenant.Id, SourceId = sample.Id }, new TenantSource { TenantId = demo.Id, SourceId = sample.Id });
        db.SaveChanges();

        _config = (ConfigurationRoot)new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Cutover:Tenant"] = "beautifulday", ["Cutover:Source"] = "roam", ["Cutover:MinListings"] = "1",
            ["Sources:roam:Vendor"] = "Spark", ["Sources:roam:AccessToken"] = ResoProviderTests.FakeToken
        }).Build();
    }

    public void Dispose() => _db.Dispose();

    private SourceCutover Cutover()
    {
        var providers = new IListingProvider[]
        {
            new SampleListingProvider(_time),
            new ResoWebApiProvider(new HandlerClients(_feed), _config, _time, new CapturingLogger<ResoWebApiProvider>(), (_, _) => Task.CompletedTask)
        };
        var sync = new ListingSyncService(_db, providers, _time, new CapturingLogger<ListingSyncService>());
        return new SourceCutover(_db, _config, sync, _log);
    }

    private async Task<T> Read<T>(Func<SearchDbContext, Task<T>> q) { await using var db = _db.CreateDbContext(); return await q(db); }
    private Task<List<string>> TenantSourceCodes(string tenantKey) =>
        Read(db => db.TenantSources.Where(ts => ts.Tenant.Key == tenantKey).Select(ts => ts.Source.Code).OrderBy(c => c).ToListAsync());
    private Task<bool> Enabled(string code) => Read(db => db.ListingSources.Where(s => s.Code == code).Select(s => s.Enabled).SingleAsync());

    [Fact]
    public async Task Not_configured_changes_nothing()
    {
        _config["Cutover:Tenant"] = "";
        var status = await Cutover().ApplyAsync();
        Assert.Equal(CutoverState.NotConfigured, status.State);
        Assert.Equal("not configured", status.Describe());
        Assert.False(await Enabled("roam"));
        Assert.Equal(["sample-houma"], await TenantSourceCodes("beautifulday"));
        Assert.Empty(_log.Lines);
    }

    [Fact]
    public async Task Without_a_token_it_waits_and_writes_nothing()
    {
        _config["Sources:roam:AccessToken"] = "";
        var cutover = Cutover();
        var results = await cutover.RunCycleAsync(force: false);
        Assert.Equal(CutoverState.WaitingForToken, (await cutover.PeekAsync()).State);
        Assert.Equal("beautifulday -> roam: waiting for token", (await cutover.PeekAsync()).Describe());
        Assert.False(await Enabled("roam"));
        Assert.True(await Enabled("sample-houma"));
        Assert.Equal(["sample-houma"], await TenantSourceCodes("beautifulday"));
        Assert.DoesNotContain(results, r => r.SourceCode == "roam");
    }

    [Fact]
    public async Task With_a_token_one_cycle_enables_loads_and_switches_the_tenant_and_disables_the_unused_sample()
    {
        _config["Cutover:Tenant"] = "beautifulday";
        // The demo tenant keeps the sample source in step 7 of every other test; here it moves too, so nothing subscribes to it.
        await using (var db = _db.CreateDbContext()) await db.TenantSources.Where(ts => ts.Tenant.Key == "demo").ExecuteDeleteAsync();
        var cutover = Cutover();
        var results = await cutover.RunCycleAsync(force: false);
        Assert.Contains(results, r => r.SourceCode == "roam" && r.Outcome == SyncOutcome.Success);
        var status = await cutover.PeekAsync();
        Assert.Equal(CutoverState.Switched, status.State);
        Assert.StartsWith("beautifulday -> roam: switched (", status.Describe());
        Assert.Equal(["roam"], await TenantSourceCodes("beautifulday"));
        Assert.True(await Enabled("roam"));
        Assert.False(await Enabled("sample-houma"));
        Assert.Contains(_log.Lines, l => l.Contains("source roam enabled"));
        Assert.Contains(_log.Lines, l => l.Contains("tenant beautifulday now shows roam"));
        Assert.Contains(_log.Lines, l => l.Contains("source sample-houma disabled"));
    }

    [Fact]
    public async Task Too_few_listings_keep_the_tenant_on_the_sample_source()
    {
        _config["Cutover:MinListings"] = "5000";
        var cutover = Cutover();
        await cutover.RunCycleAsync(force: false);
        var status = await cutover.PeekAsync();
        Assert.Equal(CutoverState.BelowMinimum, status.State);
        Assert.Matches(@"^beautifulday -> roam: waiting for listings \(\d+ of at least 5000\)$", status.Describe());
        Assert.Equal(["sample-houma"], await TenantSourceCodes("beautifulday"));
    }

    [Fact]
    public async Task A_failing_first_pass_leaves_the_tenant_on_the_sample_source_and_reports_loading()
    {
        _feed.Override = (_, _) => new HttpResponseMessage(HttpStatusCode.InternalServerError);
        var cutover = Cutover();
        var results = await cutover.RunCycleAsync(force: false);
        Assert.Equal(SyncOutcome.Failed, results.Single(r => r.SourceCode == "roam").Outcome);
        Assert.Equal(CutoverState.Loading, (await cutover.PeekAsync()).State);
        Assert.Equal(["sample-houma"], await TenantSourceCodes("beautifulday"));
        Assert.True(await Enabled("roam"));
    }

    [Fact]
    public async Task Pointing_the_source_back_at_the_sample_source_rolls_back()
    {
        await using (var db = _db.CreateDbContext()) await db.TenantSources.Where(ts => ts.Tenant.Key == "demo").ExecuteDeleteAsync();
        var cutover = Cutover();
        await cutover.RunCycleAsync(force: false);
        Assert.Equal(["roam"], await TenantSourceCodes("beautifulday"));

        _config["Cutover:Source"] = "sample-houma";
        _config["Cutover:MinListings"] = "100000";   // does not apply to a sample source
        await cutover.RunCycleAsync(force: false);
        Assert.Equal(CutoverState.Switched, (await cutover.PeekAsync()).State);
        Assert.Equal(["sample-houma"], await TenantSourceCodes("beautifulday"));
        Assert.True(await Enabled("sample-houma"));
        Assert.False(await Enabled("roam"));
    }

    [Fact]
    public async Task A_source_another_tenant_still_subscribes_to_is_not_disabled()
    {
        await Cutover().RunCycleAsync(force: false);
        Assert.Equal(["roam"], await TenantSourceCodes("beautifulday"));
        Assert.Equal(["sample-houma"], await TenantSourceCodes("demo"));
        Assert.True(await Enabled("sample-houma"));
    }

    [Fact]
    public async Task Applying_twice_changes_nothing_and_logs_nothing_more_and_no_log_holds_the_token()
    {
        var cutover = Cutover();
        await cutover.RunCycleAsync(force: false);
        var lines = _log.Lines.Count;
        var before = await Read(db => db.TenantSources.OrderBy(t => t.TenantId).Select(t => new { t.TenantId, t.SourceId }).ToListAsync());
        await cutover.ApplyAsync();
        await cutover.ApplyAsync();
        Assert.Equal(lines, _log.Lines.Count);
        Assert.Equal(before, await Read(db => db.TenantSources.OrderBy(t => t.TenantId).Select(t => new { t.TenantId, t.SourceId }).ToListAsync()));
        Assert.All(_log.Lines, l => Assert.DoesNotContain(ResoProviderTests.FakeToken, l));
    }

    [Fact]
    public async Task An_unknown_tenant_or_source_is_reported_and_nothing_is_written()
    {
        var cutover = Cutover();
        _config["Cutover:Tenant"] = "nobody";
        Assert.Equal(("nobody -> roam: tenant not found", CutoverState.TenantMissing), ((await cutover.ApplyAsync()).Describe(), (await cutover.PeekAsync()).State));
        _config["Cutover:Tenant"] = "beautifulday";
        _config["Cutover:Source"] = "nowhere";
        var status = await cutover.ApplyAsync();
        Assert.Equal(CutoverState.SourceMissing, status.State);
        Assert.Equal("beautifulday -> nowhere: source not found", status.Describe());
        Assert.False(await Enabled("roam"));
        Assert.Equal(["sample-houma"], await TenantSourceCodes("beautifulday"));
    }
}
