using System.Net;
using AngleSharp.Html.Parser;
using ListingSearch.Web.Data;
using ListingSearch.Web.Listings;
using ListingSearch.Web.Listings.Reso;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace ListingSearch.Tests;

/// <summary>The RESO provider inside the real sync pipeline, against a throwaway database and the fake feed.</summary>
public class ResoSyncTests : IDisposable
{
    private readonly TestDb _db = new();
    private readonly FakeFeedHandler _handler = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 7, 10, 15, 0, 0, TimeSpan.Zero));
    private readonly CapturingLogger<ResoWebApiProvider> _providerLog = new();
    private readonly CapturingLogger<ListingSyncService> _syncLog = new();

    public void Dispose() => _db.Dispose();

    private ListingSyncService Service(Dictionary<string, string?>? extra = null) =>
        new(_db, [new ResoWebApiProvider(new HandlerClients(_handler), ResoProviderTests.Config(extra), _time, _providerLog, (_, _) => Task.CompletedTask)], _time, _syncLog);

    private async Task<int> AddRoamAsync(DateTime? cursor = null)
    {
        await using var db = _db.CreateDbContext();
        var source = new ListingSource
        {
            Code = "roam", Name = "ROAM MLS", ProviderKind = ListingProviderKind.ResoWebApi, Enabled = true, MediaMode = MediaMode.RemoteUrl,
            DisplayableStatuses = "Active,Pending", ModificationCursorUtc = cursor
        };
        db.ListingSources.Add(source);
        await db.SaveChangesAsync();
        return source.Id;
    }

    [Fact]
    public async Task A_first_pass_loads_the_displayable_listings_media_and_open_houses_and_counts_every_request()
    {
        var id = await AddRoamAsync();
        var result = await Service().SyncSourceAsync(id);
        Assert.Equal(SyncOutcome.Success, result.Outcome);
        Assert.Equal((4, 4), (result.Fetched, result.Inserted));
        await using var db = _db.CreateDbContext();
        Assert.Equal(["EX100001", "EX100002", "EX100004", "EX100005"], (await db.Listings.OrderBy(l => l.ListingId).Select(l => l.ListingId).ToListAsync()));
        var first = await db.Listings.Include(l => l.Media).SingleAsync(l => l.ListingId == "EX100001");
        Assert.Equal(3, first.PhotoCount);
        Assert.Equal("https://photos.example.com/ex100001/1.jpg", first.PrimaryPhotoUrl);
        Assert.Equal("Houma", first.City);
        Assert.Equal(2, await db.OpenHouses.CountAsync());   // the third names an unknown ListingKey and is skipped
        var run = await db.SyncRuns.SingleAsync();
        Assert.Equal(5, run.Requests);                       // 2 listing pages + 1 open-house page + 2 key pages
        Assert.Contains("1 listing(s) were skipped", run.Error);
        Assert.NotNull((await db.ListingSources.SingleAsync()).ModificationCursorUtc);
    }

    [Fact]
    public async Task A_listing_missing_from_the_key_stream_is_marked_removed()
    {
        var id = await AddRoamAsync();
        await using (var db = _db.CreateDbContext())
        {
            db.Listings.Add(new Listing { SourceId = id, ListingKey = "EXKEY-GONE", ListingId = "EX-GONE", StandardStatus = "Active", ListPrice = 1, ModificationTimestamp = new DateTime(2026, 1, 1), TypeBucket = "house", AddressSlug = "" });
            await db.SaveChangesAsync();
        }
        await Service().SyncSourceAsync(id);
        await using var check = _db.CreateDbContext();
        Assert.True((await check.Listings.SingleAsync(l => l.ListingKey == "EXKEY-GONE")).Removed);
        Assert.False((await check.Listings.SingleAsync(l => l.ListingKey == "EXKEY0000000000001")).Removed);
    }

    [Fact]
    public async Task Three_retries_failing_fail_the_pass_leave_the_cursor_and_keep_the_token_out_of_every_record()
    {
        var cursor = new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc);
        var id = await AddRoamAsync(cursor);
        _handler.Override = (_, _) => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        var result = await Service().SyncSourceAsync(id);
        Assert.Equal(SyncOutcome.Failed, result.Outcome);
        Assert.Equal(4, result.Requests);
        await using var db = _db.CreateDbContext();
        var source = await db.ListingSources.SingleAsync();
        Assert.Equal(cursor, source.ModificationCursorUtc);
        var run = await db.SyncRuns.SingleAsync();
        Assert.Equal(("Failed", 4), (run.Outcome, run.Requests));
        foreach (var text in new[] { run.Error, source.LastError, result.Error }.Concat(_syncLog.Lines).Concat(_providerLog.Lines))
            Assert.DoesNotContain(ResoProviderTests.FakeToken, text ?? "");
    }

    [Fact]
    public async Task The_daily_cap_stops_the_pass_cleanly_records_the_reason_and_resumes_the_next_day()
    {
        var id = await AddRoamAsync();
        var service = Service(new() { ["Sources:roam:MaxRequestsPerDay"] = "1" });
        var first = await service.SyncSourceAsync(id);
        Assert.Equal(SyncOutcome.Failed, first.Outcome);
        Assert.Contains("daily request cap of 1", first.Error);
        Assert.Equal(1, first.Requests);
        // Same day: nothing more may be requested.
        _handler.Requests.Clear();
        var again = await service.SyncSourceAsync(id);
        Assert.Contains("daily request cap", again.Error);
        Assert.Empty(_handler.Requests);
        // Next day: the cap is fresh.
        _time.Advance(TimeSpan.FromDays(1));
        var next = await Service().SyncSourceAsync(id);
        Assert.Equal(SyncOutcome.Success, next.Outcome);
    }

    [Fact]
    public async Task A_missing_token_fails_the_pass_naming_the_key_and_makes_no_request()
    {
        var id = await AddRoamAsync();
        var result = await Service(new() { ["Sources:roam:AccessToken"] = "" }).SyncSourceAsync(id);
        Assert.Equal(SyncOutcome.Failed, result.Outcome);
        Assert.Contains("Sources:roam:AccessToken is not set", result.Error);
        Assert.Empty(_handler.Requests);
    }
}

/// <summary>The full application with the feed faked at the HTTP layer: switching the tenant to the ROAM source needs only data and configuration.</summary>
public sealed class RoamFactory : SearchFactory
{
    public FakeFeedHandler Feed { get; } = new();

    protected override IDictionary<string, string?> Settings => new Dictionary<string, string?>(base.Settings)
    {
        ["Sources:roam:Vendor"] = "Spark",
        ["Sources:roam:AccessToken"] = ResoProviderTests.FakeToken
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services => services.AddHttpClient(ResoWebApiProvider.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => Feed));
    }
}

public class RoamSwitchOverTests : IClassFixture<RoamFactory>
{
    private readonly RoamFactory _factory;
    public RoamSwitchOverTests(RoamFactory factory) => _factory = factory;

    [Fact]
    public async Task The_seeded_roam_source_is_disabled_unsubscribed_and_follows_the_ROAM_rules()
    {
        await _factory.WithDbAsync(async db =>
        {
            var roam = await db.ListingSources.SingleAsync(s => s.Code == "roam");
            Assert.Equal((false, false, ListingProviderKind.ResoWebApi, MediaMode.RemoteUrl, 60), (roam.Enabled, roam.IsSample, roam.ProviderKind, roam.MediaMode, roam.SyncIntervalMinutes));
            Assert.Equal(12, roam.MaxDataAgeHours);                 // 18.2.5
            Assert.Equal("Active,Pending", roam.DisplayableStatuses);   // 18.3.12: no Expired, Canceled, Hold, Withdrawn
            foreach (var bad in new[] { "Expired", "Canceled", "Hold", "Withdrawn" }) Assert.DoesNotContain(bad, roam.DisplayableStatuses);
            Assert.True(roam.MaxResultsPerSearch >= 500);           // 18.3.9
            Assert.True(roam.ShowSourceOnListings && roam.ShowLastUpdated && roam.RequireBrokerageNameOnEveryPage);
            Assert.Equal((AttributionLevel.OfficeAndAgent, AttributionLevel.OfficeAgentAndPhone), (roam.AttributionOnResults, roam.AttributionOnDetail));
            Assert.Contains("non-commercial", roam.DisclaimerText);
            Assert.Contains("identify prospective properties", roam.DisclaimerText);
            Assert.Contains("deemed reliable", roam.DisclaimerText);
            Assert.False(await db.TenantSources.AnyAsync(ts => ts.SourceId == roam.Id));
            return 0;
        });
    }

    [Fact]
    public async Task Switching_the_tenant_to_roam_changes_only_data_and_configuration_and_keeps_indexing_closed()
    {
        // Admin switch-over, done by hand here: enable roam, sync, subscribe beautifulday to it and unsubscribe it from the sample source in one save.
        await _factory.WithDbAsync(async db =>
        {
            (await db.ListingSources.SingleAsync(s => s.Code == "roam")).Enabled = true;
            await db.SaveChangesAsync();
            return 0;
        });
        var id = await _factory.WithDbAsync(db => db.ListingSources.Where(s => s.Code == "roam").Select(s => s.Id).SingleAsync());
        var sync = await _factory.Services.GetRequiredService<ListingSyncService>().SyncSourceAsync(id);
        Assert.Equal(SyncOutcome.Success, sync.Outcome);
        await _factory.WithDbAsync(async db =>
        {
            var tenant = await db.Tenants.SingleAsync(t => t.Key == "beautifulday");
            db.TenantSources.RemoveRange(db.TenantSources.Where(ts => ts.TenantId == tenant.Id));
            db.TenantSources.Add(new TenantSource { TenantId = tenant.Id, SourceId = id });
            await db.SaveChangesAsync();
            return 0;
        });

        var client = _factory.ClientFor("localhost");
        var home = new HtmlParser().ParseDocument(await client.GetStringAsync("/"));
        Assert.Null(home.QuerySelector(".sample-banner"));
        Assert.Equal("noindex, nofollow", Assert.Single(home.QuerySelectorAll("meta[name=robots]")).GetAttribute("content"));
        var results = new HtmlParser().ParseDocument(await client.GetStringAsync("/search"));
        var cards = results.QuerySelectorAll(".listing-card").ToList();
        Assert.Equal(2, cards.Count);   // the default search shows Active; the closed one is never displayable and the pending one needs status=pending
        Assert.Contains("Listed by Example Bayou Realty, Alex Example", cards.First().TextContent);
        Assert.Contains("Source: ROAM MLS", cards.First().TextContent);
        Assert.NotNull(results.QuerySelector(".compliance-footer"));

        // The diagnostics page reports the source and never the token.
        var request = new HttpRequestMessage(HttpMethod.Get, "/internal/diag");
        request.Headers.Add("X-Internal-Token", RoamFactory.TestToken);
        var diag = await (await client.SendAsync(request)).Content.ReadAsStringAsync();
        Assert.Contains("source roam:", diag);
        Assert.DoesNotContain(ResoProviderTests.FakeToken, diag);
    }
}
