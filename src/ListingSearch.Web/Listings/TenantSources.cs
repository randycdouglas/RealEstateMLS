using ListingSearch.Web.Data;
using ListingSearch.Web.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace ListingSearch.Web.Listings;

/// <summary>One of the current tenant's sources with the compliance values search needs.</summary>
public sealed record SourceView(int Id, string Code, string Name, bool IsSample, IReadOnlySet<string> DisplayableStatuses, int MaxResults, DateTime? LastSuccessfulSyncUtc);

/// <summary>The sources the current tenant subscribes to (LS 2.1), read once per request through a tenant-scoped context. A tenant never sees a source it does not subscribe to.</summary>
public sealed class TenantSources(IDbContextFactory<SearchDbContext> factory, TenantAccessor accessor)
{
    private Task<IReadOnlyList<SourceView>>? _sources;

    public Task<IReadOnlyList<SourceView>> GetAsync(CancellationToken ct = default)
    {
        if (accessor.Current?.Tenant is null) return Task.FromResult<IReadOnlyList<SourceView>>([]);
        return _sources ??= LoadAsync(ct);
    }

    /// <summary>True once at least one subscribed source has finished a sync. Before that, search shows "Listings are being set up."</summary>
    public async Task<bool> IsReadyAsync(CancellationToken ct = default) => (await GetAsync(ct)).Any(s => s.LastSuccessfulSyncUtc is not null);

    private async Task<IReadOnlyList<SourceView>> LoadAsync(CancellationToken ct)
    {
        if (accessor.Current?.Tenant is not { } tenant) return [];
        await using var db = await factory.CreateForTenantAsync(tenant.Id, ct);
        var rows = await db.TenantSources.AsNoTracking()
            .Where(ts => ts.Source.Enabled)
            .OrderBy(ts => ts.Priority).ThenBy(ts => ts.SourceId)
            .Select(ts => new { ts.Source.Id, ts.Source.Code, ts.Source.Name, ts.Source.IsSample, ts.Source.DisplayableStatuses, ts.Source.MaxResultsPerSearch, ts.Source.LastSuccessfulSyncUtc })
            .ToListAsync(ct);
        return rows.Select(r => new SourceView(r.Id, r.Code, r.Name, r.IsSample,
            r.DisplayableStatuses.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase),
            r.MaxResultsPerSearch, r.LastSuccessfulSyncUtc)).ToList();
    }
}
