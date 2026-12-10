using ListingSearch.Web.Tenancy;
using ListingSearch.Contract;
using ListingSearch.Web.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace ListingSearch.Web.Listings;

/// <summary>What a results card shows. Withheld addresses are already removed here.</summary>
public sealed record ListingCardModel(
    string ListingId, string Slug, decimal Price, string Status, string? Street, string? CityLine, bool AddressWithheld,
    int? Beds, decimal? Baths, int? Sqft, decimal? LotAcres, string? PhotoUrl, AttributionModel Attribution, bool IsRental = false, string PriceText = "");

/// <summary>SettingUp: no source has synced yet. Unavailable: every synced source is older than its maximum data age (LS 8). Ready: results may be shown.</summary>
public enum SearchState { SettingUp, Unavailable, Ready }

/// <param name="Total">Matches, before the result cap.</param>
/// <param name="Reachable">Matches a visitor can page through: <see cref="Total"/> limited to the tightest cap of the tenant's sources.</param>
public sealed record SearchResult(SearchState State, IReadOnlyList<ListingCardModel> Items, int Total, int Reachable, int Page, int Pages)
{
    public static readonly SearchResult SettingUp = new(SearchState.SettingUp, [], 0, 0, 1, 1);
    public static readonly SearchResult Unavailable = new(SearchState.Unavailable, [], 0, 0, 1, 1);
    public bool Capped => Total > Reachable;
}

public sealed record CityCount(string City, int Count);

/// <summary>
/// Search over the current tenant's sources (LS 6): one query, source filter then compliance filter then the visitor's filters, sort, page.
/// Only the core filters of slice L3 are applied (q, city, zip, price, beds, baths, type, status); the other contract parameters are parsed but not yet used.
/// </summary>
public sealed class ListingSearchService(IDbContextFactory<SearchDbContext> factory, TenantSources sources, TenantAccessor accessor, Microsoft.Extensions.Caching.Memory.IMemoryCache cache)
{
    /// <summary>Contract status words to the RESO <c>StandardStatus</c> values they select.</summary>
    private static readonly Dictionary<string, string> StatusNames = new()
    {
        ["active"] = "Active", ["pending"] = "Pending", ["sold"] = "Closed", ["coming"] = "Coming Soon"
    };

    public async Task<SearchResult> SearchAsync(SearchQuery query, CancellationToken ct = default)
    {
        var tenantSources = await sources.GetDisplayableAsync(ct);
        if (!await sources.IsReadyAsync(ct)) return SearchResult.SettingUp;
        if (await sources.IsUnavailableAsync(ct)) return SearchResult.Unavailable;

        await using var db = await factory.CreateDbContextAsync(ct);
        var matches = Apply(Visible(db.Listings.AsNoTracking(), tenantSources, query), query, accessor.Current?.Tenant?.OfficeMlsIds ?? []);

        var total = await matches.CountAsync(ct);
        var cap = tenantSources.Count == 0 ? 0 : tenantSources.Min(s => s.MaxResults);
        var reachable = Math.Min(total, cap);
        var pages = Math.Max(1, (reachable + SearchQuery.PageSize - 1) / SearchQuery.PageSize);
        var page = Math.Clamp(query.Page, 1, pages);

        var rows = await Sort(matches, query.Sort)
            .Skip((page - 1) * SearchQuery.PageSize).Take(Math.Min(SearchQuery.PageSize, Math.Max(0, reachable - (page - 1) * SearchQuery.PageSize)))
            .Select(l => new
            {
                l.ListingId, l.AddressSlug, l.ListPrice, l.StandardStatus, l.StreetNumber, l.StreetName, l.UnitNumber, l.UnparsedAddress,
                l.City, l.StateOrProvince, l.PostalCode, l.InternetAddressDisplayYN, l.BedroomsTotal, l.BathroomsTotalDecimal, l.LivingArea, l.LotSizeAcres, l.PrimaryPhotoUrl,
                l.SourceId, l.ListOfficeName, l.ListAgentFullName, l.ListOfficePhone, l.ListAgentPreferredPhone, l.ListAgentEmail, l.TypeBucket, l.PropertyType, l.LeaseAmountFrequency
            })
            .ToListAsync(ct);

        var items = rows.Select(r => new ListingCardModel(
            r.ListingId, r.InternetAddressDisplayYN ? r.AddressSlug : "", r.ListPrice, r.StandardStatus,
            r.InternetAddressDisplayYN ? ListingText.Street(r.StreetNumber, r.StreetName, r.UnitNumber, r.UnparsedAddress) : null,
            ListingText.CityLine(r.City, r.StateOrProvince, r.PostalCode), !r.InternetAddressDisplayYN,
            r.BedroomsTotal, r.BathroomsTotalDecimal, r.LivingArea, r.LotSizeAcres, r.PrimaryPhotoUrl,
            AttributionFor(tenantSources.FirstOrDefault(s => s.Id == r.SourceId), r.ListOfficeName, r.ListAgentFullName, r.ListOfficePhone, r.ListAgentPreferredPhone, r.ListAgentEmail), r.TypeBucket == "rental", ListingText.DisplayPrice(r.ListPrice, r.TypeBucket == "rental", r.PropertyType, r.LeaseAmountFrequency))).ToList();
        return new SearchResult(SearchState.Ready, items, total, reachable, page, pages);
    }

    private static AttributionModel AttributionFor(SourceView? s, string? office, string? agent, string? phone, string? agentPhone, string? email) =>
        s is null ? AttributionModel.None : AttributionModel.For(s.AttributionOnResults, office, agent, phone, agentPhone, email, s.ShowSource ? s.MlsName : null);

    /// <summary>The cities with displayable listings, for the home page's links and the city filter. Kept for 60 seconds per tenant (L16 4.4).</summary>
    public async Task<IReadOnlyList<CityCount>> CitiesAsync(CancellationToken ct = default)
    {
        if (accessor.Current?.Tenant is not { } tenant) return [];
        var key = "cities:" + tenant.Id;
        if (cache.TryGetValue(key, out IReadOnlyList<CityCount>? known) && known is not null) return known;
        var cities = await LoadCitiesAsync(ct);
        // An empty answer (not ready yet) is not kept, so the first sync shows up at once.
        if (cities.Count > 0) cache.Set(key, cities, TimeSpan.FromSeconds(60));
        return cities;
    }

    private async Task<IReadOnlyList<CityCount>> LoadCitiesAsync(CancellationToken ct)
    {
        var tenantSources = await sources.GetDisplayableAsync(ct);
        if (!await sources.IsReadyAsync(ct)) return [];
        await using var db = await factory.CreateDbContextAsync(ct);
        var rows = await Visible(db.Listings.AsNoTracking(), tenantSources, new SearchQuery())
            .Where(l => l.City != null && l.City != "")
            .Where(l => l.TypeBucket != "rental")
            .GroupBy(l => l.City!)
            .Select(g => new { City = g.Key, Count = g.Count() })
            .OrderBy(g => g.City)
            .ToListAsync(ct);
        return rows.Select(r => new CityCount(r.City, r.Count)).ToList();
    }

    private static IQueryable<Listing> Visible(IQueryable<Listing> listings, IReadOnlyList<SourceView> tenantSources, SearchQuery query)
    {
        var asked = query.Status.Where(StatusNames.ContainsKey).Select(s => StatusNames[s]).ToList();
        return ListingVisibility.Visible(listings, tenantSources, s => asked.Where(s.DisplayableStatuses.Contains));
    }
    /// <param name="officeIds">The tenant's own office IDs; <c>ours=1</c> keeps only their listings, and is ignored while none are recorded (L10-R).</param>
    private static IQueryable<Listing> Apply(IQueryable<Listing> l, SearchQuery q, IReadOnlyList<string> officeIds)
    {
        if (!string.IsNullOrWhiteSpace(q.Q))
        {
            // City, ZIP, subdivision or the start of an address; an address that is withheld online is never matched.
            var text = q.Q.Trim();
            l = l.Where(x => x.City == text || x.PostalCode == text || x.SubdivisionName == text || x.ListingId == text
                || x.SubdivisionName!.StartsWith(text)
                || x.InternetAddressDisplayYN && ((x.StreetNumber + " " + x.StreetName).StartsWith(text) || x.UnparsedAddress!.StartsWith(text)));
        }
        if (q.Ours && officeIds.Count > 0) { var ids = officeIds.ToList(); l = l.Where(x => ids.Contains(x.ListOfficeMlsId!)); }
        if (q.City.Count > 0) { var cities = q.City.ToList(); l = l.Where(x => cities.Contains(x.City!)); }
        if (q.Zip.Count > 0) { var zips = q.Zip.ToList(); l = l.Where(x => zips.Contains(x.PostalCode!)); }
        if (q.MinPrice is { } min) l = l.Where(x => x.ListPrice >= min);
        if (q.MaxPrice is { } max) l = l.Where(x => x.ListPrice <= max);
        if (q.Beds is { } beds) l = l.Where(x => x.BedroomsTotal >= beds);
        if (q.Baths is { } baths) l = l.Where(x => x.BathroomsTotalDecimal >= baths);
        if (q.Type.Count > 0) { var types = q.Type.ToList(); l = l.Where(x => types.Contains(x.TypeBucket)); }
        else l = l.Where(x => x.TypeBucket != "rental");   // no type chosen: for-sale results only; rentals appear under type=rental
        return l;
    }

    /// <summary>Every order ends in the row id so a page boundary never repeats or skips a listing.</summary>
    private static IOrderedQueryable<Listing> Sort(IQueryable<Listing> l, string sort) => sort switch
    {
        "price-asc" => l.OrderBy(x => x.ListPrice).ThenBy(x => x.Id),
        "price-desc" => l.OrderByDescending(x => x.ListPrice).ThenBy(x => x.Id),
        "sqft-desc" => l.OrderByDescending(x => x.LivingArea).ThenBy(x => x.Id),
        "beds-desc" => l.OrderByDescending(x => x.BedroomsTotal).ThenBy(x => x.Id),
        "updated" => l.OrderByDescending(x => x.ModificationTimestamp).ThenBy(x => x.Id),
        "lot-desc" => l.OrderByDescending(x => x.LotSizeAcres).ThenBy(x => x.Id),
        "year-desc" => l.OrderByDescending(x => x.YearBuilt).ThenBy(x => x.Id),
        _ => l.OrderByDescending(x => x.OnMarketDate).ThenBy(x => x.Id)
    };
}
