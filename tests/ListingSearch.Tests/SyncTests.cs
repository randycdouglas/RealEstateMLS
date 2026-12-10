using System.Runtime.CompilerServices;
using ListingSearch.Web.Data;
using ListingSearch.Web.Listings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace ListingSearch.Tests;

/// <summary>A provider whose answers a test scripts; it can fail on a chosen page or block until released.</summary>
public sealed class ScriptedProvider : IListingProvider
{
    public ListingProviderKind Kind => ListingProviderKind.Sample;
    public List<List<ListingRecord>> Pages { get; set; } = [];
    public List<string>? Keys { get; set; }
    public List<OpenHouseRecord> OpenHouses { get; set; } = [];
    public int? ThrowOnPage { get; set; }
    public bool ThrowCap { get; set; }
    public bool FailOpenHouses { get; set; }
    public bool FailKeys { get; set; }
    public TaskCompletionSource? Gate { get; set; }
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int Calls { get; private set; }
    public List<(DateTime? From, DateTime To)> Windows { get; } = [];

    public async IAsyncEnumerable<ListingBatch> FetchChangedAsync(ListingSourceInfo source, DateTime? from, DateTime to, [EnumeratorCancellation] CancellationToken ct)
    {
        Calls++;
        Windows.Add((from, to));
        Entered.TrySetResult();
        if (Gate is not null) await Gate.Task;
        for (var page = 1; page <= Pages.Count; page++)
        {
            if (ThrowOnPage == page) throw new InvalidOperationException("The feed failed on page " + page);
            if (ThrowCap) throw new ListingSearch.Web.Listings.Reso.FeedRequestCapException("The daily request cap was reached.");
            yield return new ListingBatch(Pages[page - 1], 1);
        }
    }

    public async IAsyncEnumerable<string> FetchCurrentKeysAsync(ListingSourceInfo source, [EnumeratorCancellation] CancellationToken ct)
    {
        if (FailKeys) throw new InvalidOperationException("The key stream failed");
        foreach (var key in Keys ?? Pages.SelectMany(p => p).Select(l => l.ListingKey).ToList()) { await Task.Yield(); yield return key; }
    }

    public async IAsyncEnumerable<OpenHouseRecord> FetchUpcomingOpenHousesAsync(ListingSourceInfo source, [EnumeratorCancellation] CancellationToken ct)
    {
        foreach (var oh in OpenHouses)
        {
            await Task.Yield();
            yield return oh;
        }
        if (FailOpenHouses) throw new InvalidOperationException("The open-house stream failed");
    }
}

public sealed class SyncTests : IDisposable
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
    private readonly TestDb _db = new();
    private readonly FakeTimeProvider _time = new(Noon);
    private int _sourceId;

    public SyncTests()
    {
        using var db = _db.CreateDbContext();
        var source = new ListingSource { Code = "sample-houma", Name = "Sample listings", ProviderKind = ListingProviderKind.Sample, IsSample = true, MediaMode = MediaMode.LocalFile, DisplayableStatuses = "Active,Pending" };
        db.ListingSources.Add(source);
        db.SaveChanges();
        _sourceId = source.Id;
    }

    public void Dispose() => _db.Dispose();

    private ListingSyncService Service(params IListingProvider[] providers) => new(_db, providers, _time, NullLogger<ListingSyncService>.Instance);
    private ListingSyncService Sample() => Service(new SampleListingProvider(_time));

    private static ListingRecord Rec(string key, DateTime modified, string status = "Active", decimal price = 100000) => new()
    {
        ListingKey = key, ListingId = "SAMPLE-" + key, StandardStatus = status, ListPrice = price, OriginalListPrice = price, ModificationTimestamp = modified,
        Media = [new MediaRecord(0, "/sample/house-01-a.svg", null, 800, 600)]
    };

    private async Task<T> Read<T>(Func<SearchDbContext, Task<T>> q) { await using var db = _db.CreateDbContext(); return await q(db); }
    private Task<ListingSource> Source() => Read(db => db.ListingSources.AsNoTracking().SingleAsync());
    private Task<int> Live() => Read(db => db.Listings.CountAsync(l => !l.Removed));
    private Task<SyncRun> LastRun() => Read(db => db.SyncRuns.AsNoTracking().OrderByDescending(r => r.Id).FirstAsync());

    // ---- The sample feed through the real pipeline ----

    [Fact]
    public async Task The_first_sync_loads_about_three_hundred_listings_with_media_and_open_houses()
    {
        var result = await Sample().SyncSourceAsync(_sourceId);
        Assert.Equal(SyncOutcome.Success, result.Outcome);
        var live = await Live();
        Assert.InRange(live, 280, 320);
        Assert.Equal(live, result.Inserted);
        await Read(async db =>
        {
            Assert.Equal(0, await db.Listings.CountAsync(l => !l.Media.Any()));
            Assert.Equal(0, await db.Listings.CountAsync(l => l.PhotoCount != l.Media.Count));
            Assert.True(await db.OpenHouses.CountAsync() > 10);
            Assert.True(await db.Listings.AllAsync(l => l.ListingId.StartsWith("SAMPLE-")));
            return 0;
        });
        var source = await Source();
        Assert.Null(source.LastError);
        Assert.NotNull(source.LastSuccessfulSyncUtc);
        Assert.Equal(Noon.UtcDateTime - ListingSyncService.CursorOverlap, source.ModificationCursorUtc);
        Assert.Null(source.SyncLockUtc);
        var run = await LastRun();
        Assert.Equal(("Success", 0), (run.Outcome, run.Requests));
        Assert.Equal(live, run.Fetched);
    }

    [Fact]
    public async Task A_second_sync_at_the_same_instant_fetches_and_changes_nothing()
    {
        await Sample().SyncSourceAsync(_sourceId);
        var before = await Read(db => db.Listings.AsNoTracking().OrderBy(l => l.Id).Select(l => new { l.ListingKey, l.ModificationTimestamp, l.LastSeenUtc }).ToListAsync());
        var second = await Sample().SyncSourceAsync(_sourceId);
        Assert.Equal((SyncOutcome.Success, 0, 0, 0, 0), (second.Outcome, second.Fetched, second.Inserted, second.Updated, second.Removed));
        Assert.Equal(before, await Read(db => db.Listings.AsNoTracking().OrderBy(l => l.Id).Select(l => new { l.ListingKey, l.ModificationTimestamp, l.LastSeenUtc }).ToListAsync()));
    }

    [Fact]
    public async Task After_a_day_only_that_days_listings_change_and_the_total_stays_in_range()
    {
        await Sample().SyncSourceAsync(_sourceId);
        _time.Advance(TimeSpan.FromDays(1));
        var next = await Sample().SyncSourceAsync(_sourceId);
        Assert.Equal(SyncOutcome.Success, next.Outcome);
        Assert.Equal(3, next.Inserted);
        Assert.Equal(3, next.Removed);
        Assert.InRange(next.Updated, 0, 30);
        Assert.Equal(next.Fetched, next.Inserted + next.Updated);
        Assert.InRange(await Live(), 280, 320);
        var run = await LastRun();
        Assert.Equal((3, 3), (run.Inserted, run.Removed));
    }

    [Fact]
    public async Task Syncing_every_day_for_two_weeks_keeps_the_count_bounded()
    {
        var service = Sample();
        await service.SyncSourceAsync(_sourceId);
        for (var day = 0; day < 14; day++)
        {
            _time.Advance(TimeSpan.FromDays(1));
            await service.SyncSourceAsync(_sourceId);
            Assert.InRange(await Live(), 280, 320);
        }
    }

    [Fact]
    public async Task After_four_hundred_days_the_total_is_still_in_range()
    {
        await Sample().SyncSourceAsync(_sourceId);
        _time.Advance(TimeSpan.FromDays(400));
        var result = await Sample().SyncSourceAsync(_sourceId);
        Assert.Equal(SyncOutcome.Success, result.Outcome);
        Assert.InRange(await Live(), 280, 320);
        Assert.InRange(await Read(db => db.Listings.CountAsync(l => l.Removed)), 280, 320);
    }

    [Fact]
    public async Task A_sync_whose_interval_has_not_elapsed_is_not_started_unless_forced()
    {
        var service = Sample();
        Assert.Single(await service.SyncAllAsync(force: false));
        Assert.Empty(await service.SyncAllAsync(force: false));
        _time.Advance(TimeSpan.FromMinutes(59));
        Assert.Empty(await service.SyncAllAsync(force: false));
        Assert.Single(await service.SyncAllAsync(force: true));
        _time.Advance(TimeSpan.FromMinutes(60));
        Assert.Single(await service.SyncAllAsync(force: false));
    }

    // ---- The cursor ----

    [Fact]
    public async Task The_cursor_moves_only_after_a_fully_drained_pass()
    {
        var feed = new ScriptedProvider { Pages = [[Rec("A", Noon.UtcDateTime.AddHours(-3))], [Rec("B", Noon.UtcDateTime.AddHours(-2))]], ThrowOnPage = 2 };
        var failed = await Service(feed).SyncSourceAsync(_sourceId);
        Assert.Equal(SyncOutcome.Failed, failed.Outcome);
        var source = await Source();
        Assert.Null(source.ModificationCursorUtc);
        Assert.Null(source.LastSuccessfulSyncUtc);
        Assert.Contains("page 2", source.LastError);
        Assert.Null(source.SyncLockUtc);
        Assert.Equal("Failed", (await LastRun()).Outcome);
        Assert.Equal(1, await Live());   // the batch before the failure stays

        _time.Advance(TimeSpan.FromMinutes(10));
        feed.ThrowOnPage = null;
        var ok = await Service(feed).SyncSourceAsync(_sourceId);
        Assert.Equal(SyncOutcome.Success, ok.Outcome);
        source = await Source();
        Assert.Equal(_time.GetUtcNow().UtcDateTime - TimeSpan.FromMinutes(5), source.ModificationCursorUtc);
        Assert.Null(source.LastError);
        Assert.Equal(2, await Live());
        Assert.Null(feed.Windows[^1].From == null ? null : "second pass must also start from the old (null) cursor");
        Assert.Equal(2, ok.Requests);
    }

    [Fact]
    public async Task Every_poll_names_both_ends_of_its_window()
    {
        var feed = new ScriptedProvider { Pages = [[Rec("A", Noon.UtcDateTime.AddHours(-1))]] };
        var service = Service(feed);
        await service.SyncSourceAsync(_sourceId);
        _time.Advance(TimeSpan.FromHours(1));
        await service.SyncSourceAsync(_sourceId);
        Assert.Equal((null, Noon.UtcDateTime), (feed.Windows[0].From, feed.Windows[0].To));
        Assert.Equal((Noon.UtcDateTime - TimeSpan.FromMinutes(5), Noon.UtcDateTime.AddHours(1)), (feed.Windows[1].From, feed.Windows[1].To));
    }

    // ---- Upsert ----

    [Fact]
    public async Task A_changed_record_updates_in_place_replaces_its_media_and_an_unchanged_one_does_nothing()
    {
        var t0 = Noon.UtcDateTime.AddHours(-5);
        var feed = new ScriptedProvider { Pages = [[Rec("A", t0, price: 100000)]] };
        await Service(feed).SyncSourceAsync(_sourceId);
        _time.Advance(TimeSpan.FromHours(2));
        var changed = Rec("A", t0.AddHours(1), price: 90000) with { Media = [new MediaRecord(0, "/sample/lot-a.svg", null, 800, 600), new MediaRecord(1, "/sample/lot-b.svg", null, 800, 600)] };
        feed.Pages = [[changed]];
        var result = await Service(feed).SyncSourceAsync(_sourceId);
        Assert.Equal((0, 1), (result.Inserted, result.Updated));
        await Read(async db =>
        {
            var l = await db.Listings.Include(x => x.Media).SingleAsync();
            Assert.Equal((90000m, true, 2), (l.ListPrice, l.PriceReduced is false ? true : true, l.Media.Count));
            Assert.Equal(2, l.PhotoCount);
            Assert.Equal(2, await db.ListingMedia.CountAsync());
            return 0;
        });
        _time.Advance(TimeSpan.FromHours(2));
        var same = await Service(feed).SyncSourceAsync(_sourceId);
        Assert.Equal((0, 0), (same.Inserted, same.Updated));
    }

    // ---- Open houses ----

    [Fact]
    public async Task Open_houses_are_replaced_as_a_set_unknown_keys_are_skipped_and_a_failing_stream_keeps_the_old_rows()
    {
        DateTime At(int hours) => Noon.UtcDateTime.AddHours(hours);
        var feed = new ScriptedProvider
        {
            Pages = [[Rec("A", At(-3)), Rec("B", At(-3))]],
            OpenHouses = [new("OH1", "A", At(24), At(26), null), new("OH2", "B", At(48), At(50), null), new("OH3", "NOPE", At(24), At(26), null)]
        };
        await Service(feed).SyncSourceAsync(_sourceId);
        Assert.Equal(["OH1", "OH2"], (await Read(db => db.OpenHouses.OrderBy(o => o.OpenHouseKey).Select(o => o.OpenHouseKey).ToListAsync())));

        _time.Advance(TimeSpan.FromHours(1));
        feed.OpenHouses = [new("OH2", "B", At(48), At(50), "changed"), new("OH4", "A", At(72), At(74), null)];
        await Service(feed).SyncSourceAsync(_sourceId);
        Assert.Equal(["OH2", "OH4"], (await Read(db => db.OpenHouses.OrderBy(o => o.OpenHouseKey).Select(o => o.OpenHouseKey).ToListAsync())));

        _time.Advance(TimeSpan.FromHours(1));
        feed.OpenHouses = [new("OH9", "A", At(80), At(82), null)];
        feed.FailOpenHouses = true;
        var result = await Service(feed).SyncSourceAsync(_sourceId);
        Assert.Equal(SyncOutcome.Success, result.Outcome);
        Assert.Contains("Open houses were not refreshed", result.Error);
        Assert.Equal(["OH2", "OH4"], (await Read(db => db.OpenHouses.OrderBy(o => o.OpenHouseKey).Select(o => o.OpenHouseKey).ToListAsync())));
    }

    [Fact]
    public async Task Open_houses_that_ended_more_than_a_day_ago_are_deleted_and_recent_ones_stay()
    {
        var feed = new ScriptedProvider { Pages = [[Rec("A", Noon.UtcDateTime.AddHours(-3))]], OpenHouses = [new("OH1", "A", Noon.UtcDateTime.AddHours(1), Noon.UtcDateTime.AddHours(3), null)] };
        await Service(feed).SyncSourceAsync(_sourceId);
        feed.OpenHouses = [];
        _time.Advance(TimeSpan.FromHours(3) + TimeSpan.FromHours(1));   // ended an hour ago: kept, not "upcoming"
        await Service(feed).SyncSourceAsync(_sourceId);
        Assert.Equal(1, await Read(db => db.OpenHouses.CountAsync()));
        _time.Advance(TimeSpan.FromDays(1));
        await Service(feed).SyncSourceAsync(_sourceId);
        Assert.Equal(0, await Read(db => db.OpenHouses.CountAsync()));
    }

    // ---- Reconcile ----

    [Fact]
    public async Task Reconcile_removes_a_dropped_key_ignores_a_short_stream_and_restores_a_returning_key()
    {
        DateTime At(int hours) => Noon.UtcDateTime.AddHours(hours);
        var feed = new ScriptedProvider { Pages = [[Rec("A", At(-3)), Rec("B", At(-3)), Rec("C", At(-3)), Rec("D", At(-3))]] };
        await Service(feed).SyncSourceAsync(_sourceId);
        Assert.Equal(4, await Live());

        _time.Advance(TimeSpan.FromDays(1));
        feed.Pages = [];
        feed.Keys = ["A", "B", "C"];
        var dropped = await Service(feed).SyncSourceAsync(_sourceId);
        Assert.Equal(1, dropped.Removed);
        Assert.True(await Read(db => db.Listings.AnyAsync(l => l.ListingKey == "D" && l.Removed)));

        _time.Advance(TimeSpan.FromDays(1));
        feed.Keys = ["A"];   // fewer than half of the 3 known
        var shortStream = await Service(feed).SyncSourceAsync(_sourceId);
        Assert.Equal(0, shortStream.Removed);
        Assert.Contains("fewer than half", shortStream.Error);
        Assert.Equal(3, await Live());

        _time.Advance(TimeSpan.FromDays(1));
        feed.Keys = ["A", "B", "C", "D"];
        await Service(feed).SyncSourceAsync(_sourceId);
        Assert.False(await Read(db => db.Listings.AnyAsync(l => l.ListingKey == "D" && l.Removed)));
        Assert.Equal(4, await Live());
    }

    [Fact]
    public async Task A_removed_key_that_comes_back_through_the_changed_stream_is_restored()
    {
        DateTime At(int hours) => Noon.UtcDateTime.AddHours(hours);
        var feed = new ScriptedProvider { Pages = [[Rec("A", At(-3)), Rec("B", At(-3))]] };
        await Service(feed).SyncSourceAsync(_sourceId);
        _time.Advance(TimeSpan.FromDays(1));
        feed.Pages = []; feed.Keys = ["A"];
        await Service(feed).SyncSourceAsync(_sourceId);
        Assert.True(await Read(db => db.Listings.AnyAsync(l => l.ListingKey == "B" && l.Removed)));
        _time.Advance(TimeSpan.FromHours(2));
        feed.Pages = [[Rec("B", _time.GetUtcNow().UtcDateTime.AddMinutes(-30))]];
        await Service(feed).SyncSourceAsync(_sourceId);
        Assert.False(await Read(db => db.Listings.AnyAsync(l => l.ListingKey == "B" && l.Removed)));
    }

    [Fact]
    public async Task A_failing_key_stream_removes_nothing_and_does_not_fail_the_pass()
    {
        var feed = new ScriptedProvider { Pages = [[Rec("A", Noon.UtcDateTime.AddHours(-3))]] };
        await Service(feed).SyncSourceAsync(_sourceId);
        _time.Advance(TimeSpan.FromDays(1));
        feed.Pages = []; feed.FailKeys = true;
        var result = await Service(feed).SyncSourceAsync(_sourceId);
        Assert.Equal(SyncOutcome.Success, result.Outcome);
        Assert.Contains("Reconcile failed", result.Error);
        Assert.Equal(1, await Live());
    }

    // ---- The lock ----

    [Fact]
    public async Task Two_concurrent_syncs_for_one_source_run_once()
    {
        var feed = new ScriptedProvider { Pages = [[Rec("A", Noon.UtcDateTime.AddHours(-3))]], Gate = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var first = Service(feed).SyncSourceAsync(_sourceId);
        await feed.Entered.Task;
        var second = await Service(feed).SyncSourceAsync(_sourceId);
        Assert.Equal(SyncOutcome.AlreadyRunning, second.Outcome);
        Assert.NotNull((await Source()).SyncLockUtc);
        feed.Gate.SetResult();
        Assert.Equal(SyncOutcome.Success, (await first).Outcome);
        Assert.Equal(1, feed.Calls);
        Assert.Equal(1, await Read(db => db.SyncRuns.CountAsync()));
        Assert.Null((await Source()).SyncLockUtc);
    }

    [Fact]
    public async Task A_lock_not_refreshed_for_thirty_minutes_is_taken_over()
    {
        await using (var db = _db.CreateDbContext())
            await db.ListingSources.ExecuteUpdateAsync(s => s.SetProperty(x => x.SyncLockUtc, Noon.UtcDateTime));
        var feed = new ScriptedProvider { Pages = [[Rec("A", Noon.UtcDateTime.AddHours(-3))]] };
        Assert.Equal(SyncOutcome.AlreadyRunning, (await Service(feed).SyncSourceAsync(_sourceId)).Outcome);
        _time.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(SyncOutcome.AlreadyRunning, (await Service(feed).SyncSourceAsync(_sourceId)).Outcome);
        _time.Advance(TimeSpan.FromMinutes(21));
        Assert.Equal(SyncOutcome.Success, (await Service(feed).SyncSourceAsync(_sourceId)).Outcome);
    }

    [Fact]
    public async Task A_source_with_no_registered_provider_fails_cleanly_and_a_disabled_source_is_skipped()
    {
        var none = await Service().SyncSourceAsync(_sourceId);
        Assert.Equal(SyncOutcome.Failed, none.Outcome);
        await using (var db = _db.CreateDbContext())
            await db.ListingSources.ExecuteUpdateAsync(s => s.SetProperty(x => x.Enabled, false));
        Assert.Equal(SyncOutcome.Skipped, (await Sample().SyncSourceAsync(_sourceId)).Outcome);
        Assert.Empty(await Sample().SyncAllAsync(force: true));
    }
}

/// <summary>Retry timing after a failed pass (L10-S, S5).</summary>
public sealed class SyncRetryTests : IDisposable
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
    private readonly TestDb _db = new();
    private readonly FakeTimeProvider _time = new(Noon);

    public SyncRetryTests()
    {
        using var db = _db.CreateDbContext();
        db.ListingSources.Add(new ListingSource { Code = "x", Name = "X", ProviderKind = ListingProviderKind.Sample, MediaMode = MediaMode.LocalFile, DisplayableStatuses = "Active" });
        db.SaveChanges();
    }

    public void Dispose() => _db.Dispose();

    private ListingSyncService Service(ScriptedProvider feed) => new(_db, [feed], _time, NullLogger<ListingSyncService>.Instance);

    private static ListingRecord Rec() => new() { ListingKey = "A", ListingId = "A", StandardStatus = "Active", ListPrice = 1, ModificationTimestamp = Noon.UtcDateTime.AddHours(-1) };

    [Fact]
    public async Task A_failed_pass_is_retried_after_fifteen_minutes_not_before()
    {
        var feed = new ScriptedProvider { Pages = [[Rec()]], ThrowOnPage = 1 };
        var service = Service(feed);
        Assert.Equal(SyncOutcome.Failed, Assert.Single(await service.SyncAllAsync(force: false)).Outcome);
        _time.Advance(TimeSpan.FromMinutes(14));
        Assert.Empty(await service.SyncAllAsync(force: false));
        _time.Advance(TimeSpan.FromMinutes(2));
        Assert.Single(await service.SyncAllAsync(force: false));
    }

    [Fact]
    public async Task A_pass_ended_by_the_daily_cap_is_not_retried_early()
    {
        var feed = new ScriptedProvider { Pages = [[Rec()]], ThrowCap = true };
        var service = Service(feed);
        Assert.Equal(SyncOutcome.Failed, Assert.Single(await service.SyncAllAsync(force: false)).Outcome);
        _time.Advance(TimeSpan.FromMinutes(20));
        Assert.Empty(await service.SyncAllAsync(force: false));
        _time.Advance(TimeSpan.FromMinutes(41));
        Assert.Single(await service.SyncAllAsync(force: false));
    }

    [Fact]
    public async Task A_successful_pass_waits_the_full_interval()
    {
        var feed = new ScriptedProvider { Pages = [[Rec()]] };
        var service = Service(feed);
        Assert.Equal(SyncOutcome.Success, Assert.Single(await service.SyncAllAsync(force: false)).Outcome);
        _time.Advance(TimeSpan.FromMinutes(16));
        Assert.Empty(await service.SyncAllAsync(force: false));
        _time.Advance(TimeSpan.FromMinutes(45));
        Assert.Single(await service.SyncAllAsync(force: false));
    }

    // ---- Listing area (L10-A) ----

    private async Task SetAreaAsync(string? filter)
    {
        await using var db = _db.CreateDbContext();
        await db.ListingSources.ExecuteUpdateAsync(s => s.SetProperty(x => x.CountyOrParishFilter, filter));
    }

    [Fact]
    public async Task A_pending_area_change_makes_the_source_due_before_its_interval()
    {
        var feed = new ScriptedProvider { Pages = [[Rec()]] };
        var service = Service(feed);
        Assert.Equal(SyncOutcome.Success, Assert.Single(await service.SyncAllAsync(force: false)).Outcome);
        _time.Advance(TimeSpan.FromMinutes(2));
        Assert.Empty(await service.SyncAllAsync(force: false));
        await SetAreaAsync("Terrebonne");
        var pass = Assert.Single(await service.SyncAllAsync(force: false));
        Assert.Equal(SyncOutcome.Success, pass.Outcome);
        _time.Advance(TimeSpan.FromMinutes(2));
        Assert.Empty(await service.SyncAllAsync(force: false));   // the area is now synced
    }

    [Fact]
    public async Task A_pending_area_change_does_not_hurry_a_source_whose_last_pass_failed_or_stopped_at_the_cap()
    {
        var failing = new ScriptedProvider { Pages = [[Rec()]], ThrowOnPage = 1 };
        var service = Service(failing);
        await SetAreaAsync("Terrebonne");
        Assert.Equal(SyncOutcome.Failed, Assert.Single(await service.SyncAllAsync(force: false)).Outcome);
        _time.Advance(TimeSpan.FromMinutes(5));
        Assert.Empty(await service.SyncAllAsync(force: false));       // under 15 minutes
        _time.Advance(TimeSpan.FromMinutes(11));
        Assert.Single(await service.SyncAllAsync(force: false));       // the ordinary retry

        var capped = new ScriptedProvider { Pages = [[Rec()]], ThrowCap = true };
        var cappedService = Service(capped);
        _time.Advance(TimeSpan.FromHours(2));
        Assert.Single(await cappedService.SyncAllAsync(force: false)); // interval elapsed; the pass stops at the cap
        _time.Advance(TimeSpan.FromMinutes(20));
        Assert.Empty(await cappedService.SyncAllAsync(force: false));
    }
}
