using ListingSearch.Web.Data;
using ListingSearch.Web.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace ListingSearch.Web.Listings;

/// <summary>The MLS logo as the compliance footer needs it: stored media name and intrinsic size.</summary>
public sealed record SourceLogo(string FileName, int Width, int Height);

/// <summary>
/// One of the current tenant's sources with the compliance profile pages need (LS 8). <see cref="SoldCutoffUtc"/> is the earliest close date a sold listing may have
/// (null = no limit); <see cref="Stale"/> is true when the source's data is older than its maximum age (never when the maximum is null).
/// </summary>
public sealed record SourceView(
    int Id, string Code, string Name, bool IsSample, IReadOnlySet<string> DisplayableStatuses, int MaxResults, DateTime? LastSuccessfulSyncUtc,
    string MlsName, SourceLogo? MlsLogo, string? DisclaimerText, string? CopyrightText, bool ShowLastUpdated,
    AttributionLevel AttributionOnResults, AttributionLevel AttributionOnDetail, string ListingIdLabel,
    bool RequireBrokerageName, bool ShowFairHousingMark, DateTime? SoldCutoffUtc, bool Stale, bool ShowSource = false);

/// <summary>The sources the current tenant subscribes to (LS 2.1), read once per request through a tenant-scoped context. A tenant never sees a source it does not subscribe to.</summary>
public sealed class TenantSources(IDbContextFactory<SearchDbContext> factory, TenantAccessor accessor, TimeProvider time)
{
    private Task<IReadOnlyList<SourceView>>? _sources;

    /// <summary>Every enabled source the tenant subscribes to, stale ones included (the footer still names them).</summary>
    public Task<IReadOnlyList<SourceView>> GetAsync(CancellationToken ct = default)
    {
        if (accessor.Current?.Tenant is null) return Task.FromResult<IReadOnlyList<SourceView>>([]);
        return _sources ??= LoadAsync(ct);
    }

    /// <summary>The sources whose listings may be shown right now: a source whose data is older than its <c>MaxDataAgeHours</c> contributes nothing (LS 8).</summary>
    public async Task<IReadOnlyList<SourceView>> GetDisplayableAsync(CancellationToken ct = default) => (await GetAsync(ct)).Where(s => !s.Stale).ToList();

    /// <summary>True once at least one subscribed source has finished a sync. Before that, search shows "Listings are being set up."</summary>
    public async Task<bool> IsReadyAsync(CancellationToken ct = default) => (await GetAsync(ct)).Any(s => s.LastSuccessfulSyncUtc is not null);

    /// <summary>True when the tenant has synced data but every synced source is past its maximum age: pages show the unavailable notice and no listings.</summary>
    public async Task<bool> IsUnavailableAsync(CancellationToken ct = default)
    {
        var synced = (await GetAsync(ct)).Where(s => s.LastSuccessfulSyncUtc is not null).ToList();
        return synced.Count > 0 && synced.All(s => s.Stale);
    }

    private async Task<IReadOnlyList<SourceView>> LoadAsync(CancellationToken ct)
    {
        if (accessor.Current?.Tenant is not { } tenant) return [];
        var now = time.GetUtcNow().UtcDateTime;
        await using var db = await factory.CreateForTenantAsync(tenant.Id, ct);
        var rows = await db.TenantSources.AsNoTracking()
            .Where(ts => ts.Source.Enabled)
            .OrderBy(ts => ts.Priority).ThenBy(ts => ts.SourceId)
            .Select(ts => new
            {
                ts.Source.Id, ts.Source.Code, ts.Source.Name, ts.Source.IsSample, ts.Source.DisplayableStatuses, ts.Source.MaxResultsPerSearch, ts.Source.LastSuccessfulSyncUtc,
                ts.Source.MlsDisplayName, ts.Source.DisclaimerText, ts.Source.CopyrightText, ts.Source.ShowLastUpdated, ts.Source.AttributionOnResults, ts.Source.AttributionOnDetail,
                ts.Source.ShowListingIdLabel, ts.Source.ShowSourceOnListings, ts.Source.RequireBrokerageNameOnEveryPage, ts.Source.ShowFairHousingMark, ts.Source.SoldDisplayMonths, ts.Source.MaxDataAgeHours,
                Logo = ts.Source.MlsLogoMedia == null ? null : new { ts.Source.MlsLogoMedia.FileName, ts.Source.MlsLogoMedia.Width, ts.Source.MlsLogoMedia.Height }
            })
            .ToListAsync(ct);
        return rows.Select(r =>
        {
            var statuses = r.DisplayableStatuses.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var stale = r.MaxDataAgeHours is { } hours && r.LastSuccessfulSyncUtc is { } last && now - last > TimeSpan.FromHours(hours);
            return new SourceView(r.Id, r.Code, r.Name, r.IsSample, statuses, r.MaxResultsPerSearch, r.LastSuccessfulSyncUtc,
                string.IsNullOrWhiteSpace(r.MlsDisplayName) ? r.Name : r.MlsDisplayName.Trim(),
                r.Logo is null ? null : new SourceLogo(r.Logo.FileName, r.Logo.Width, r.Logo.Height),
                NullIfBlank(r.DisclaimerText), NullIfBlank(r.CopyrightText), r.ShowLastUpdated, r.AttributionOnResults, r.AttributionOnDetail,
                string.IsNullOrWhiteSpace(r.ShowListingIdLabel) ? "Listing #" : r.ShowListingIdLabel.Trim(),
                r.RequireBrokerageNameOnEveryPage, r.ShowFairHousingMark,
                r.SoldDisplayMonths is { } months && statuses.Contains("Closed") ? now.AddMonths(-months) : null, stale, r.ShowSourceOnListings);
        }).ToList();
    }

    private static string? NullIfBlank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
