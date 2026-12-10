using ListingSearch.Web.Data;
using ListingSearch.Web.Listings;
using ListingSearch.Web.Listings.Reso;
using Microsoft.EntityFrameworkCore;

namespace ListingSearch.Tests;

/// <summary>The per-source photo-host allowlist and property-type exclusion (L10-S, S6 and S7), offline.</summary>
public sealed class SourceRuleTests : IDisposable
{
    private readonly FakeFeedHandler _handler = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 7, 10, 15, 0, 0, TimeSpan.Zero));
    private readonly CapturingLogger<ResoWebApiProvider> _log = new();
    private readonly TestDb _db = new();
    private static readonly DateTime To = new(2026, 7, 10, 15, 0, 0, DateTimeKind.Utc);

    public void Dispose() => _db.Dispose();

    private ResoWebApiProvider Provider(Dictionary<string, string?>? extra = null) =>
        new(new HandlerClients(_handler), ResoProviderTests.Config(extra), _time, _log, (_, _) => Task.CompletedTask);

    private static async Task<List<ListingBatch>> All(IAsyncEnumerable<ListingBatch> stream) { var list = new List<ListingBatch>(); await foreach (var x in stream) list.Add(x); return list; }

    [Fact]
    public async Task A_photo_on_a_host_outside_the_allowlist_is_dropped_and_the_hosts_are_reported_once_per_pass()
    {
        var batches = await All(Provider(new() { ["Sources:roam:MediaHosts:0"] = "Other.Example.com" }).FetchChangedAsync(ResoProviderTests.Source(), null, To, default));
        Assert.All(batches.SelectMany(b => b.Listings), l => Assert.Empty(l.Media));
        var warning = Assert.Single(_log.Lines, l => l.Contains("MediaHosts"));
        Assert.Contains("photos.example.com", warning);
        Assert.DoesNotContain(ResoProviderTests.FakeToken, warning);
    }

    [Fact]
    public async Task Photos_on_an_allowed_host_are_kept_without_any_report()
    {
        var batches = await All(Provider(new() { ["Sources:roam:MediaHosts:0"] = "PHOTOS.example.com" }).FetchChangedAsync(ResoProviderTests.Source(), null, To, default));
        Assert.Equal(3, batches.SelectMany(b => b.Listings).Single(l => l.ListingId == "EX100001").Media.Count);
        Assert.DoesNotContain(_log.Lines, l => l.Contains("MediaHosts"));
    }

    [Fact]
    public async Task An_empty_list_keeps_every_https_photo()
    {
        var batches = await All(Provider().FetchChangedAsync(ResoProviderTests.Source(), null, To, default));
        Assert.Equal(3, batches.SelectMany(b => b.Listings).Single(l => l.ListingId == "EX100001").Media.Count);
        Assert.DoesNotContain(_log.Lines, l => l.Contains("MediaHosts"));
    }

    [Fact]
    public async Task Excluded_property_types_are_left_out_and_counted()
    {
        var batches = await All(Provider(new() { ["Sources:roam:ExcludePropertyTypes:0"] = "land" }).FetchChangedAsync(ResoProviderTests.Source(), null, To, default));
        var kept = batches.SelectMany(b => b.Listings).ToList();
        Assert.DoesNotContain(kept, l => l.PropertyType == "Land");
        Assert.Equal(1, batches.Sum(b => b.Excluded));
        Assert.Contains(kept, l => l.ListingId == "EX100001");
    }

    [Fact]
    public async Task The_sync_note_mentions_the_listings_left_out_by_the_property_type_rule()
    {
        int id;
        await using (var db = _db.CreateDbContext())
        {
            var source = new ListingSource { Code = "roam", Name = "ROAM MLS", ProviderKind = ListingProviderKind.ResoWebApi, MediaMode = MediaMode.RemoteUrl, DisplayableStatuses = "Active,Pending" };
            db.ListingSources.Add(source);
            await db.SaveChangesAsync();
            id = source.Id;
        }
        var sync = new ListingSyncService(_db, [Provider(new() { ["Sources:roam:ExcludePropertyTypes:0"] = "Land" })], _time, new CapturingLogger<ListingSyncService>());
        var result = await sync.SyncSourceAsync(id);
        Assert.Equal(SyncOutcome.Success, result.Outcome);
        Assert.Contains("1 listing(s) were left out by the source's property-type rule.", result.Error);
        await using var check = _db.CreateDbContext();
        Assert.False(await check.Listings.AnyAsync(l => l.PropertyType == "Land"));
    }
}
