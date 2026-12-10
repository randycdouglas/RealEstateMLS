using ListingSearch.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace ListingSearch.Web.Listings;

public enum SyncOutcome { Success, Failed, AlreadyRunning, Skipped }

public sealed record SyncResult(string SourceCode, SyncOutcome Outcome, int Fetched = 0, int Inserted = 0, int Updated = 0, int Removed = 0, int Requests = 0, string? Error = null);

/// <summary>
/// The sync pipeline (LS 5.3): lock, incremental fetch with a two-ended window, upsert in batches, open houses, reconcile, bookkeeping.
/// Search never calls a feed; everything reaches the local tables through here.
/// </summary>
public sealed class ListingSyncService(IDbContextFactory<SearchDbContext> factory, IEnumerable<IListingProvider> providers, TimeProvider time, ILogger<ListingSyncService> log)
{
    public const int BatchSize = 200;
    public static readonly TimeSpan CursorOverlap = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan StaleLock = TimeSpan.FromMinutes(30);
    /// <summary>A source whose last started pass did not succeed is retried after this long instead of after its full interval (never after a daily-cap stop).</summary>
    public static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan ReconcileEvery = TimeSpan.FromHours(23);
    public static readonly TimeSpan PastOpenHouseKept = TimeSpan.FromDays(1);

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    /// <summary>Runs every enabled source whose interval has elapsed, or every enabled source when <paramref name="force"/> is true.</summary>
    public async Task<IReadOnlyList<SyncResult>> SyncAllAsync(bool force, CancellationToken ct = default)
    {
        List<(int Id, DateTime? Started, int Interval, DateTime? Succeeded, string? Error, string? Filter, string? Synced)> sources;
        await using (var db = await factory.CreateUnscopedAsync(ct))
        {
            sources = (await db.ListingSources.AsNoTracking().Where(s => s.Enabled).Select(s => new { s.Id, s.LastSyncStartedUtc, s.SyncIntervalMinutes, s.LastSuccessfulSyncUtc, s.LastError, s.CountyOrParishFilter, s.SyncedCountyOrParishFilter }).ToListAsync(ct))
                .Select(s => (s.Id, s.LastSyncStartedUtc, s.SyncIntervalMinutes, s.LastSuccessfulSyncUtc, s.LastError, s.CountyOrParishFilter, s.SyncedCountyOrParishFilter)).ToList();
        }
        var results = new List<SyncResult>();
        foreach (var (id, started, interval, succeeded, error, filter, synced) in sources)
        {
            var failedLast = started is not null && (succeeded is null || succeeded < started)
                && Now - started.Value >= RetryAfterFailure && !(error ?? "").StartsWith(nameof(Reso.FeedRequestCapException), StringComparison.Ordinal);
            // A pending area change is due on the next poll, unless the last pass failed (then the retry rule above applies).
            var areaDue = !AreaFilter.Same(filter, synced) && started is not null && succeeded is not null && succeeded >= started;
            var due = force || started is null || Now - started.Value >= TimeSpan.FromMinutes(interval) || failedLast || areaDue;
            if (!due) continue;
            results.Add(await SyncSourceAsync(id, ct));
        }
        return results;
    }

    public async Task<SyncResult> SyncSourceAsync(int sourceId, CancellationToken ct = default)
    {
        ListingSourceInfo info;
        DateTime? cursor, lastReconcile;
        IReadOnlyList<string> area;
        string? areaStored;
        bool areaChanged;
        await using (var db = await factory.CreateUnscopedAsync(ct))
        {
            var source = await db.ListingSources.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sourceId, ct);
            if (source is null) return new SyncResult("?", SyncOutcome.Skipped, Error: "No such source.");
            var todayStart = Now.Date;
            var requestsToday = await db.SyncRuns.Where(r => r.SourceId == sourceId && r.StartedUtc >= todayStart).SumAsync(r => r.Requests, ct);
            area = AreaFilter.Parse(AreaFilter.Canonical(source.CountyOrParishFilter));
            areaStored = AreaFilter.Canonical(source.CountyOrParishFilter);
            areaChanged = !AreaFilter.Same(source.CountyOrParishFilter, source.SyncedCountyOrParishFilter);
            info = new ListingSourceInfo(source.Id, source.Code, source.Name, source.ProviderKind, source.MediaMode,
                source.DisplayableStatuses.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), source.IsSample,
                source.SoldDisplayMonths, requestsToday, area);
            cursor = source.ModificationCursorUtc;
            lastReconcile = source.LastReconcileUtc;
            // A different area: the cursor and the last reconcile describe another set of listings, so the new area is loaded in full.
            if (areaChanged) { cursor = null; lastReconcile = null; }
            if (!source.Enabled) return new SyncResult(source.Code, SyncOutcome.Skipped);
        }

        var provider = providers.FirstOrDefault(p => p.Kind == info.Kind);
        if (provider is null) return new SyncResult(info.Code, SyncOutcome.Failed, Error: $"No provider is registered for {info.Kind}.");

        var started = Now;
        if (!await TryLockAsync(sourceId, started, ct)) return new SyncResult(info.Code, SyncOutcome.AlreadyRunning);

        int runId;
        await using (var db = await factory.CreateUnscopedAsync(ct))
        {
            var run = new SyncRun { SourceId = sourceId, StartedUtc = started };
            db.SyncRuns.Add(run);
            await db.SaveChangesAsync(ct);
            runId = run.Id;
        }

        int fetched = 0, inserted = 0, updated = 0, removed = 0, requests = 0, skipped = 0, excluded = 0, outOfArea = 0;
        var notes = new List<string>();
        try
        {
            // Incremental fetch: a two-ended window, upsert per batch. The cursor moves only after the stream is drained without error.
            await foreach (var batch in provider.FetchChangedAsync(info, cursor, started, ct))
            {
                requests += batch.Requests; skipped += batch.Skipped; excluded += batch.Excluded; outOfArea += batch.OutOfArea;
                foreach (var chunk in batch.Listings.Chunk(BatchSize))
                {
                    var (i, u) = await UpsertAsync(info, chunk, ct);
                    fetched += chunk.Length; inserted += i; updated += u;
                }
                await HeartbeatAsync(sourceId, ct);
            }
            // A new area: listings outside it are deleted (a failure here fails the pass with the cursor and the synced area untouched).
            if (areaChanged && area.Count > 0)
            {
                var deleted = await RemoveOutsideAreaAsync(sourceId, area, ct);
                removed += deleted;
                if (deleted > 0) notes.Add($"{deleted} listing(s) outside the area were deleted.");
            }
            if (areaChanged) notes.Insert(0, "The listing area changed; the new area was loaded in full.");
            await using (var db = await factory.CreateUnscopedAsync(ct))
            {
                var cursorUtc = started - CursorOverlap;
                if (areaChanged)
                    await db.ListingSources.Where(s => s.Id == sourceId).ExecuteUpdateAsync(s => s
                        .SetProperty(x => x.ModificationCursorUtc, cursorUtc).SetProperty(x => x.SyncedCountyOrParishFilter, areaStored).SetProperty(x => x.LastReconcileUtc, (DateTime?)null), ct);
                else
                    await db.ListingSources.Where(s => s.Id == sourceId).ExecuteUpdateAsync(s => s
                        .SetProperty(x => x.ModificationCursorUtc, cursorUtc).SetProperty(x => x.SyncedCountyOrParishFilter, areaStored), ct);
            }

            // Open houses: a failing stream leaves the previous rows.
            try { await ReplaceOpenHousesAsync(info, provider, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                notes.Add("Open houses were not refreshed: " + Short(ex));
                log.LogWarning(ex, "Open-house refresh failed for source {Source}.", info.Code);
            }

            // Reconcile at most daily; a failing or implausible key stream removes nothing.
            if (lastReconcile is null || Now - lastReconcile.Value >= ReconcileEvery)
            {
                try
                {
                    var (gone, reconciled) = await ReconcileAsync(info, provider, ct);
                    removed += gone;
                    if (reconciled)
                        await using (var db = await factory.CreateUnscopedAsync(ct))
                            await db.ListingSources.Where(s => s.Id == sourceId).ExecuteUpdateAsync(s => s.SetProperty(x => x.LastReconcileUtc, Now), ct);
                    else notes.Add("Reconcile skipped: the key stream returned fewer than half the known listings.");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    notes.Add("Reconcile failed: " + Short(ex));
                    log.LogWarning(ex, "Reconcile failed for source {Source}.", info.Code);
                }
            }

            if (provider is IFeedRequestMeter meter) requests = meter.TakeRequests(info.Code);
            if (skipped > 0)
            {
                notes.Add($"{skipped} listing(s) were skipped because the feed hid or left out a required value (price, status or MLS number).");
                log.LogWarning("Source {Source}: {Skipped} listing(s) skipped (masked or missing required value).", info.Code, skipped);
            }
            if (outOfArea > 0) notes.Add($"{outOfArea} listing(s) outside the chosen parishes were left out.");
            if (excluded > 0) notes.Add($"{excluded} listing(s) were left out by the source's property-type rule.");
            var finished = Now;
            var note = notes.Count == 0 ? null : string.Join(" ", notes);
            await FinishAsync(sourceId, runId, "Success", fetched, inserted, updated, removed, requests, note, finished, success: true, ct);
            return new SyncResult(info.Code, SyncOutcome.Success, fetched, inserted, updated, removed, requests, note);
        }
        catch (Exception ex)
        {
            if (provider is IFeedRequestMeter failedMeter) requests = failedMeter.TakeRequests(info.Code);
            var message = Short(ex);
            log.LogError(ex, "Sync failed for source {Source}.", info.Code);
            await FinishAsync(sourceId, runId, "Failed", fetched, inserted, updated, removed, requests, message, Now, success: false, CancellationToken.None);
            return new SyncResult(info.Code, SyncOutcome.Failed, fetched, inserted, updated, removed, requests, message);
        }
    }

    /// <summary>
    /// Hard-deletes stored listings whose parish is not in <paramref name="names"/> (soft removal would keep their media, and reconcile's half rule would refuse the volume).
    /// Rows go in slices of 200; the database cascades media and open houses; the lock is refreshed after each slice.
    /// </summary>
    private async Task<int> RemoveOutsideAreaAsync(int sourceId, IReadOnlyList<string> names, CancellationToken ct)
    {
        var total = 0;
        while (true)
        {
            int deleted;
            await using (var db = await factory.CreateUnscopedAsync(ct))
            {
                db.Database.SetCommandTimeout(TimeSpan.FromSeconds(120));
                var ids = await db.Listings.Where(l => l.SourceId == sourceId && (l.CountyOrParish == null || !names.Contains(l.CountyOrParish)))
                    .OrderBy(l => l.Id).Select(l => l.Id).Take(200).ToListAsync(ct);
                if (ids.Count == 0) break;
                deleted = await db.Listings.Where(l => ids.Contains(l.Id)).ExecuteDeleteAsync(ct);
            }
            total += deleted;
            await HeartbeatAsync(sourceId, ct);
        }
        return total;
    }

    private static string Short(Exception ex)
    {
        var text = ex.GetType().Name + ": " + ex.Message;
        return text.Length <= 500 ? text : text[..500];
    }

    /// <summary>Compare-and-set on the source row, so two instances cannot overlap. A lock not refreshed for 30 minutes is taken over.</summary>
    private async Task<bool> TryLockAsync(int sourceId, DateTime now, CancellationToken ct)
    {
        var stale = now - StaleLock;
        await using var db = await factory.CreateUnscopedAsync(ct);
        var rows = await db.ListingSources.Where(s => s.Id == sourceId && (s.SyncLockUtc == null || s.SyncLockUtc < stale))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.SyncLockUtc, now).SetProperty(x => x.LastSyncStartedUtc, now), ct);
        return rows == 1;
    }

    private async Task HeartbeatAsync(int sourceId, CancellationToken ct)
    {
        var now = Now;
        await using var db = await factory.CreateUnscopedAsync(ct);
        await db.ListingSources.Where(s => s.Id == sourceId).ExecuteUpdateAsync(s => s.SetProperty(x => x.SyncLockUtc, now), ct);
    }

    private async Task FinishAsync(int sourceId, int runId, string outcome, int fetched, int inserted, int updated, int removed, int requests, string? error, DateTime finished, bool success, CancellationToken ct)
    {
        await using var db = await factory.CreateUnscopedAsync(ct);
        await db.SyncRuns.Where(r => r.Id == runId).ExecuteUpdateAsync(r => r
            .SetProperty(x => x.Outcome, outcome).SetProperty(x => x.FinishedUtc, finished).SetProperty(x => x.Fetched, fetched).SetProperty(x => x.Inserted, inserted)
            .SetProperty(x => x.Updated, updated).SetProperty(x => x.Removed, removed).SetProperty(x => x.Requests, requests).SetProperty(x => x.Error, error), ct);
        if (success)
            await db.ListingSources.Where(s => s.Id == sourceId).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.LastSuccessfulSyncUtc, finished).SetProperty(x => x.LastError, (string?)null).SetProperty(x => x.SyncLockUtc, (DateTime?)null), ct);
        else
            await db.ListingSources.Where(s => s.Id == sourceId).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.LastError, error).SetProperty(x => x.SyncLockUtc, (DateTime?)null), ct);
    }

    /// <summary>One transaction per batch: insert new keys, update changed ones, restore removed ones, replace media. A record whose timestamp is unchanged changes nothing.</summary>
    private async Task<(int Inserted, int Updated)> UpsertAsync(ListingSourceInfo info, ListingRecord[] records, CancellationToken ct)
    {
        await using var db = await factory.CreateUnscopedAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var keys = records.Select(r => r.ListingKey).Distinct().ToList();
        var existing = await db.Listings.Include(l => l.Media).Where(l => l.SourceId == info.Id && keys.Contains(l.ListingKey)).ToDictionaryAsync(l => l.ListingKey, ct);
        var now = Now;
        int inserted = 0, updated = 0;
        foreach (var record in records)
        {
            if (existing.TryGetValue(record.ListingKey, out var listing))
            {
                if (!listing.Removed && listing.ModificationTimestamp == record.ModificationTimestamp && listing.LeaseAmountFrequency == record.LeaseAmountFrequency) continue;
                ListingMapper.Apply(listing, record, now);
                db.ListingMedia.RemoveRange(listing.Media);
                listing.Media = MediaRows(record);
                updated++;
            }
            else
            {
                listing = new Listing { SourceId = info.Id };
                ListingMapper.Apply(listing, record, now);
                listing.Media = MediaRows(record);
                db.Listings.Add(listing);
                existing[record.ListingKey] = listing;
                inserted++;
            }
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return (inserted, updated);
    }

    private static List<ListingMedia> MediaRows(ListingRecord r) =>
        r.Media.OrderBy(m => m.Order).Select((m, n) => new ListingMedia { Order = n, Url = m.Url, Caption = m.Caption, Width = m.Width, Height = m.Height }).ToList();

    /// <summary>The stream is read completely before anything is deleted, so a failing stream leaves the previous rows.</summary>
    private async Task ReplaceOpenHousesAsync(ListingSourceInfo info, IListingProvider provider, CancellationToken ct)
    {
        var fresh = new List<OpenHouseRecord>();
        await foreach (var oh in provider.FetchUpcomingOpenHousesAsync(info, ct)) fresh.Add(oh);

        await using var db = await factory.CreateUnscopedAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = Now;
        var oldCutoff = now - PastOpenHouseKept;
        await db.OpenHouses.Where(o => o.Listing.SourceId == info.Id && (o.EndUtc > now || o.EndUtc < oldCutoff)).ExecuteDeleteAsync(ct);

        var keys = fresh.Select(o => o.ListingKey).Distinct().ToList();
        var ids = await db.Listings.Where(l => l.SourceId == info.Id && keys.Contains(l.ListingKey)).Select(l => new { l.ListingKey, l.Id }).ToDictionaryAsync(l => l.ListingKey, l => l.Id, ct);
        foreach (var oh in fresh)
        {
            if (!ids.TryGetValue(oh.ListingKey, out var listingId)) continue;   // unknown ListingKey: skipped
            db.OpenHouses.Add(new OpenHouse { ListingId = listingId, OpenHouseKey = oh.OpenHouseKey, StartUtc = oh.StartUtc, EndUtc = oh.EndUtc, Remarks = oh.Remarks });
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>Marks listings the feed no longer exposes as Removed and restores any that returned. Returns (removed, performed); not performed when the stream looks wrong.</summary>
    private async Task<(int Removed, bool Performed)> ReconcileAsync(ListingSourceInfo info, IListingProvider provider, CancellationToken ct)
    {
        var current = new HashSet<string>(StringComparer.Ordinal);
        await foreach (var key in provider.FetchCurrentKeysAsync(info, ct)) current.Add(key);

        await using var db = await factory.CreateUnscopedAsync(ct);
        var known = await db.Listings.Where(l => l.SourceId == info.Id).Select(l => new { l.Id, l.ListingKey, l.Removed }).ToListAsync(ct);
        var knownLive = known.Count(k => !k.Removed);
        if (knownLive > 0 && current.Count * 2 < knownLive) return (0, false);

        var gone = known.Where(k => !k.Removed && !current.Contains(k.ListingKey)).Select(k => k.Id).ToList();
        var back = known.Where(k => k.Removed && current.Contains(k.ListingKey)).Select(k => k.Id).ToList();
        foreach (var chunk in gone.Chunk(1000)) await db.Listings.Where(l => chunk.Contains(l.Id)).ExecuteUpdateAsync(s => s.SetProperty(x => x.Removed, true), ct);
        foreach (var chunk in back.Chunk(1000)) await db.Listings.Where(l => chunk.Contains(l.Id)).ExecuteUpdateAsync(s => s.SetProperty(x => x.Removed, false), ct);
        return (gone.Count, true);
    }
}
