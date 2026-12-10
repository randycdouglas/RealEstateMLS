using ListingSearch.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace ListingSearch.Web.Listings;

// L10-S: the feed switch-over, as desired state in configuration (Cutover:Tenant, Cutover:Source). Removed again when the platform admin slice (L10) lands.

public enum CutoverState { NotConfigured, TenantMissing, SourceMissing, WaitingForToken, Loading, BelowMinimum, Switched }

/// <summary>Where the switch-over stands. <see cref="Describe"/> is the text after <c>cutover: </c> in <c>/internal/diag</c>. Holds tenant keys and source codes only, never a configuration value.</summary>
public sealed record CutoverStatus(CutoverState State, string? TenantKey, string? SourceCode, int Listings, int MinListings)
{
    public string Describe()
    {
        if (State == CutoverState.NotConfigured) return "not configured";
        var head = $"{TenantKey} -> {SourceCode}: ";
        return head + State switch
        {
            CutoverState.TenantMissing => "tenant not found",
            CutoverState.SourceMissing => "source not found",
            CutoverState.WaitingForToken => "waiting for token",
            CutoverState.Loading => $"loading ({Listings} listings so far)",
            CutoverState.BelowMinimum => $"waiting for listings ({Listings} of at least {MinListings})",
            CutoverState.Switched => $"switched ({Listings} listings)",
            _ => "unknown"
        };
    }
}

/// <summary>
/// Applies <c>Cutover:Tenant</c> / <c>Cutover:Source</c> on every sync cycle (L10-S, S2/S3): enables the target source, waits for its first successful pass and
/// enough stored listings, then swaps the tenant's subscription in one transaction and disables sources no tenant uses any more. Idempotent; does nothing while
/// the feed token is missing. Rollback is the same key pointed back at the sample source.
/// </summary>
public sealed class SourceCutover(IDbContextFactory<SearchDbContext> factory, IConfiguration config, ListingSyncService sync, ILogger<SourceCutover> log)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CutoverState? _lastLogged;

    /// <summary>Read-only: the state the next <see cref="ApplyAsync"/> starts from (a source that is ready but not yet swapped reads as loading).</summary>
    public async Task<CutoverStatus> PeekAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateUnscopedAsync(ct);
        return (await EvaluateAsync(db, write: false, [], ct)).Status;
    }

    public async Task<CutoverStatus> ApplyAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var db = await factory.CreateUnscopedAsync(ct);
            var messages = new List<string>();
            var (status, _) = await EvaluateAsync(db, write: true, messages, ct);
            foreach (var message in messages) log.LogWarning("{Message}", message);
            if (messages.Count == 0 && status.State != _lastLogged && status.State != CutoverState.NotConfigured)
                log.LogWarning("Cutover: {Status}.", status.Describe());
            _lastLogged = status.State;
            return status;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Apply, then one sync pass over the due sources, then Apply again so a pass that just finished switches the tenant in the same cycle.</summary>
    public async Task<IReadOnlyList<SyncResult>> RunCycleAsync(bool force, CancellationToken ct = default)
    {
        await ApplyAsync(ct);
        var results = await sync.SyncAllAsync(force, ct);
        await ApplyAsync(ct);
        return results;
    }

    private async Task<(CutoverStatus Status, bool Wrote)> EvaluateAsync(SearchDbContext db, bool write, List<string> messages, CancellationToken ct)
    {
        var tenantKey = (config["Cutover:Tenant"] ?? "").Trim();
        var sourceCode = (config["Cutover:Source"] ?? "").Trim();
        var minListings = int.TryParse(config["Cutover:MinListings"], out var min) && min > 0 ? min : 1;
        CutoverStatus Status(CutoverState state, int listings = 0) => new(state, tenantKey, sourceCode, listings, minListings);

        if (tenantKey.Length == 0 || sourceCode.Length == 0) return (new CutoverStatus(CutoverState.NotConfigured, null, null, 0, minListings), false);
        var tenant = await db.Tenants.FirstOrDefaultAsync(t => t.Key == tenantKey, ct);
        if (tenant is null) return (Status(CutoverState.TenantMissing), false);
        var target = await db.ListingSources.FirstOrDefaultAsync(s => s.Code == sourceCode, ct);
        if (target is null) return (Status(CutoverState.SourceMissing), false);

        var subscribedIds = await db.TenantSources.Where(ts => ts.TenantId == tenant.Id).Select(ts => ts.SourceId).ToListAsync(ct);
        var subscribed = subscribedIds.Count == 1 && subscribedIds[0] == target.Id;

        if (target.ProviderKind == ListingProviderKind.ResoWebApi && string.IsNullOrWhiteSpace(config[$"Sources:{target.Code}:AccessToken"]) && !subscribed)
            return (Status(CutoverState.WaitingForToken), false);

        var wrote = false;
        if (!target.Enabled && write)
        {
            target.Enabled = true;
            await db.SaveChangesAsync(ct);
            wrote = true;
            messages.Add($"Cutover: source {target.Code} enabled; the first load starts.");
        }

        var count = await db.Listings.CountAsync(l => l.SourceId == target.Id && !l.Removed, ct);
        if (!subscribed)
        {
            if (target.LastSuccessfulSyncUtc is null || !target.Enabled) return (Status(CutoverState.Loading, count), wrote);
            if (!target.IsSample && count < minListings) return (Status(CutoverState.BelowMinimum, count), wrote);
            if (!write) return (Status(CutoverState.Loading, count), wrote);

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            db.TenantSources.RemoveRange(await db.TenantSources.Where(ts => ts.TenantId == tenant.Id && ts.SourceId != target.Id).ToListAsync(ct));
            if (!subscribedIds.Contains(target.Id)) db.TenantSources.Add(new TenantSource { TenantId = tenant.Id, SourceId = target.Id, Priority = 0 });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            wrote = true;
            messages.Add($"Cutover: tenant {tenant.Key} now shows {target.Code} ({count} listings).");
        }

        if (write)
        {
            var unused = await db.ListingSources.Where(s => s.Enabled && s.Id != target.Id && !db.TenantSources.Any(ts => ts.SourceId == s.Id)).ToListAsync(ct);
            foreach (var source in unused)
            {
                source.Enabled = false;
                messages.Add($"Cutover: source {source.Code} disabled (no tenant subscribes to it).");
            }
            if (unused.Count > 0) { await db.SaveChangesAsync(ct); wrote = true; }
        }
        return (Status(CutoverState.Switched, count), wrote);
    }
}
