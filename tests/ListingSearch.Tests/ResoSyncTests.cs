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

    private async Task<int> AddRoamAsync(DateTime? cursor = null, string? filter = null, string? synced = null)
    {
        await using var db = _db.CreateDbContext();
        var source = new ListingSource
        {
            Code = "roam", Name = "ROAM MLS", ProviderKind = ListingProviderKind.ResoWebApi, Enabled = true, MediaMode = MediaMode.RemoteUrl,
            DisplayableStatuses = "Active,Pending", ModificationCursorUtc = cursor, CountyOrParishFilter = filter, SyncedCountyOrParishFilter = synced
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

    // ---- Listing area (L10-A) ----

    private static Listing Stored(int sourceId, string key, string? parish) => new()
    {
        SourceId = sourceId, ListingKey = key, ListingId = key, StandardStatus = "Active", ListPrice = 1, ModificationTimestamp = new DateTime(2026, 1, 1),
        TypeBucket = "house", AddressSlug = "", CountyOrParish = parish,
        Media = [new ListingMedia { Order = 0, Url = "https://photos.example.com/" + key + ".jpg" }]
    };

    [Fact]
    public async Task An_area_with_nothing_synced_loads_in_full_then_records_the_area_and_the_cursor()
    {
        var id = await AddRoamAsync(filter: "Terrebonne,Lafourche");
        var result = await Service().SyncSourceAsync(id);
        Assert.Equal(SyncOutcome.Success, result.Outcome);
        Assert.DoesNotContain("ModificationTimestamp ge", _handler.Requests[0].Query);
        Assert.Contains("(CountyOrParish eq 'Lafourche' or CountyOrParish eq 'Terrebonne')", _handler.Requests[0].Query);
        Assert.Contains("The listing area changed; the new area was loaded in full.", result.Error);
        await using var db = _db.CreateDbContext();
        var source = await db.ListingSources.SingleAsync();
        Assert.Equal("Lafourche,Terrebonne", source.SyncedCountyOrParishFilter);
        Assert.NotNull(source.ModificationCursorUtc);
        Assert.NotNull(source.LastReconcileUtc);
    }

    [Fact]
    public async Task Narrowing_the_area_deletes_the_listings_outside_it_with_their_media_and_reconcile_is_not_blocked()
    {
        var id = await AddRoamAsync(cursor: new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc), filter: "Terrebonne", synced: "Orleans,Terrebonne");
        await using (var db = _db.CreateDbContext())
        {
            for (var n = 0; n < 8; n++) db.Listings.Add(Stored(id, "OUT" + n, n == 0 ? null : "Orleans"));
            db.Listings.Add(Stored(id, "EXKEY0000000000001", "Terrebonne"));
            db.Listings.Add(Stored(id, "EXKEY0000000000002", "Terrebonne"));
            await db.SaveChangesAsync();
        }
        var result = await Service().SyncSourceAsync(id);
        Assert.Equal(SyncOutcome.Success, result.Outcome);
        Assert.Contains("8 listing(s) outside the area were deleted.", result.Error);
        Assert.DoesNotContain("Reconcile skipped", result.Error);
        await using var check = _db.CreateDbContext();
        Assert.Empty(await check.Listings.Where(l => l.ListingKey.StartsWith("OUT")).ToListAsync());
        Assert.Equal(0, await check.ListingMedia.CountAsync(m => m.Url.Contains("/OUT")));
        Assert.Equal(3, await check.Listings.CountAsync(l => !l.Removed));   // EXKEY1, 2 and 5 are Terrebonne; 4 (Lafourche) is out
        var source = await check.ListingSources.SingleAsync();
        Assert.Equal("Terrebonne", source.SyncedCountyOrParishFilter);
        Assert.NotNull(source.LastReconcileUtc);
        Assert.Contains("(CountyOrParish eq 'Terrebonne')", _handler.Requests[0].Query);
        Assert.DoesNotContain("ModificationTimestamp ge", _handler.Requests[0].Query);   // the cursor was ignored
    }

    [Fact]
    public async Task Widening_to_everywhere_sends_no_lower_bound_and_the_synced_area_becomes_null()
    {
        var id = await AddRoamAsync(cursor: new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc), filter: null, synced: "Terrebonne");
        var result = await Service().SyncSourceAsync(id);
        Assert.Equal(SyncOutcome.Success, result.Outcome);
        Assert.DoesNotContain("ModificationTimestamp ge", _handler.Requests[0].Query);
        Assert.DoesNotContain("CountyOrParish eq", _handler.Requests[0].Query);
        await using var db = _db.CreateDbContext();
        Assert.Null((await db.ListingSources.SingleAsync()).SyncedCountyOrParishFilter);
        Assert.Equal(4, await db.Listings.CountAsync());
    }

    [Fact]
    public async Task A_failed_pass_for_a_changed_area_leaves_the_cursor_and_the_synced_area_alone()
    {
        var cursor = new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc);
        var id = await AddRoamAsync(cursor, filter: "Terrebonne", synced: "Lafourche");
        _handler.Override = (_, _) => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        Assert.Equal(SyncOutcome.Failed, (await Service().SyncSourceAsync(id)).Outcome);
        await using var db = _db.CreateDbContext();
        var source = await db.ListingSources.SingleAsync();
        Assert.Equal((cursor, "Lafourche"), (source.ModificationCursorUtc, source.SyncedCountyOrParishFilter));
    }

    [Fact]
    public async Task An_unchanged_area_sends_the_cursor_as_the_lower_bound()
    {
        var id = await AddRoamAsync(cursor: new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc), filter: "Terrebonne,Lafourche", synced: "lafourche,Terrebonne");
        var result = await Service().SyncSourceAsync(id);
        Assert.Equal(SyncOutcome.Success, result.Outcome);
        Assert.Contains("ModificationTimestamp ge 2026-07-01T00:00:00Z", _handler.Requests[0].Query);
        Assert.DoesNotContain("area changed", result.Error ?? "");
    }

    [Fact]
    public async Task Records_outside_the_area_are_left_out_and_counted_in_the_note_when_the_feed_does_not_filter()
    {
        var id = await AddRoamAsync(filter: "Lafourche");
        var result = await Service(new() { ["Sources:roam:FiltersByCounty"] = "false" }).SyncSourceAsync(id);
        Assert.Equal(1, result.Inserted);
        Assert.Contains("3 listing(s) outside the chosen parishes were left out.", result.Error);
    }

    // ---- Lease frequency (L10-R) ----

    private static ListingRecord Record(string key, string? frequency) => new()
    {
        ListingKey = key, ListingId = key, StandardStatus = "Active", ListPrice = 1000, PropertyType = "Residential Lease", LeaseAmountFrequency = frequency,
        ModificationTimestamp = new DateTime(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc)
    };

    private sealed class FixedProvider(IReadOnlyList<ListingRecord> records) : IListingProvider
    {
        public ListingProviderKind Kind => ListingProviderKind.ResoWebApi;
        public async IAsyncEnumerable<ListingBatch> FetchChangedAsync(ListingSourceInfo source, DateTime? from, DateTime to, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        { await Task.CompletedTask; yield return new ListingBatch(records, 0); }
        public async IAsyncEnumerable<string> FetchCurrentKeysAsync(ListingSourceInfo source, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        { await Task.CompletedTask; foreach (var r in records) yield return r.ListingKey; }
        public async IAsyncEnumerable<OpenHouseRecord> FetchUpcomingOpenHousesAsync(ListingSourceInfo source, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        { await Task.CompletedTask; yield break; }
    }

    [Fact]
    public async Task An_unchanged_timestamp_with_a_new_lease_frequency_is_updated_and_nothing_changed_is_skipped()
    {
        var id = await AddRoamAsync();
        async Task<SyncResult> Pass(string? frequency)
        {
            await using (var db = _db.CreateDbContext()) await db.ListingSources.Where(s => s.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.ModificationCursorUtc, (DateTime?)null));
            return await new ListingSyncService(_db, [new FixedProvider([Record("LEASE-1", frequency)])], _time, _syncLog).SyncSourceAsync(id);
        }

        var first = await Pass(null);
        Assert.Equal((1, 0), (first.Inserted, first.Updated));
        var same = await Pass(null);
        Assert.Equal((0, 0), (same.Inserted, same.Updated));
        var changed = await Pass("Annually");
        Assert.Equal((0, 1), (changed.Inserted, changed.Updated));
        await using (var db = _db.CreateDbContext()) Assert.Equal("Annually", (await db.Listings.SingleAsync(l => l.ListingKey == "LEASE-1")).LeaseAmountFrequency);
        var again = await Pass("Annually");
        Assert.Equal((0, 0), (again.Inserted, again.Updated));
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
