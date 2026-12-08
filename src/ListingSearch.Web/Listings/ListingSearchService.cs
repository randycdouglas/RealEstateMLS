using System.Linq.Expressions;
using ListingSearch.Contract;
using ListingSearch.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace ListingSearch.Web.Listings;

/// <summary>What a results card shows. Withheld addresses are already removed here.</summary>
public sealed record ListingCardModel(
    string ListingId, string Slug, decimal Price, string Status, string? Street, string? CityLine, bool AddressWithheld,
    int? Beds, decimal? Baths, int? Sqft, decimal? LotAcres, string? PhotoUrl);

public enum SearchState { SettingUp, Ready }

/// <param name="Total">Matches, before the result cap.</param>
/// <param name="Reachable">Matches a visitor can page through: <see cref="Total"/> limited to the tightest cap of the tenant's sources.</param>
public sealed record SearchResult(SearchState State, IReadOnlyList<ListingCardModel> Items, int Total, int Reachable, int Page, int Pages)
{
    public static readonly SearchResult SettingUp = new(SearchState.SettingUp, [], 0, 0, 1, 1);
    public bool Capped => Total > Reachable;
}

public sealed record CityCount(string City, int Count);

/// <summary>
/// Search over the current tenant's sources (LS 6): one query, source filter then compliance filter then the visitor's filters, sort, page.
/// Only the core filters of slice L3 are applied (q, city, zip, price, beds, baths, type, status); the other contract parameters are parsed but not yet used.
/// </summary>
public sealed class ListingSearchService(IDbContextFactory<SearchDbContext> factory, TenantSources sources)
{
    /// <summary>Contract status words to the RESO <c>StandardStatus</c> values they select.</summary>
    private static readonly Dictionary<string, string> StatusNames = new()
    {
        ["active"] = "Active", ["pending"] = "Pending", ["sold"] = "Closed", ["coming"] = "Coming Soon"
    };

    public async Task<SearchResult> SearchAsync(SearchQuery query, CancellationToken ct = default)
    {
        var tenantSources = await sources.GetAsync(ct);
        if (!await sources.IsReadyAsync(ct)) return SearchResult.SettingUp;

        await using var db = await factory.CreateDbContextAsync(ct);
        var matches = Apply(Visible(db.Listings.AsNoTracking(), tenantSources, query), query);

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
                l.City, l.StateOrProvince, l.PostalCode, l.InternetAddressDisplayYN, l.BedroomsTotal, l.BathroomsTotalDecimal, l.LivingArea, l.LotSizeAcres, l.PrimaryPhotoUrl
            })
            .ToListAsync(ct);

        var items = rows.Select(r => new ListingCardModel(
            r.ListingId, r.InternetAddressDisplayYN ? r.AddressSlug : "", r.ListPrice, r.StandardStatus,
            r.InternetAddressDisplayYN ? ListingText.Street(r.StreetNumber, r.StreetName, r.UnitNumber, r.UnparsedAddress) : null,
            ListingText.CityLine(r.City, r.StateOrProvince, r.PostalCode), !r.InternetAddressDisplayYN,
            r.BedroomsTotal, r.BathroomsTotalDecimal, r.LivingArea, r.LotSizeAcres, r.PrimaryPhotoUrl)).ToList();
        return new SearchResult(SearchState.Ready, items, total, reachable, page, pages);
    }

    /// <summary>The cities with displayable listings, for the home page's links and the city filter.</summary>
    public async Task<IReadOnlyList<CityCount>> CitiesAsync(CancellationToken ct = default)
    {
        var tenantSources = await sources.GetAsync(ct);
        if (!await sources.IsReadyAsync(ct)) return [];
        await using var db = await factory.CreateDbContextAsync(ct);
        var rows = await Visible(db.Listings.AsNoTracking(), tenantSources, new SearchQuery())
            .Where(l => l.City != null && l.City != "")
            .GroupBy(l => l.City!)
            .Select(g => new { City = g.Key, Count = g.Count() })
            .OrderBy(g => g.City)
            .ToListAsync(ct);
        return rows.Select(r => new CityCount(r.City, r.Count)).ToList();
    }

    /// <summary>
    /// The source and compliance filters: only the tenant's own sources, only listings the seller allows online and the feed still carries, and only statuses the
    /// visitor asked for that the listing's source may display. Everything else narrows this set.
    /// </summary>
    private static IQueryable<Listing> Visible(IQueryable<Listing> listings, IReadOnlyList<SourceView> tenantSources, SearchQuery query)
    {
        listings = listings.Where(l => !l.Removed && l.InternetEntireListingDisplayYN);
        var asked = query.Status.Where(StatusNames.ContainsKey).Select(s => StatusNames[s]).ToList();

        // Sources that allow the same statuses share one predicate.
        var groups = tenantSources
            .Select(s => (s.Id, Statuses: asked.Where(s.DisplayableStatuses.Contains).ToList()))
            .Where(s => s.Statuses.Count > 0)
            .GroupBy(s => string.Join("|", s.Statuses.Order()))
            .Select(g => (Ids: g.Select(s => s.Id).ToList(), Statuses: g.First().Statuses))
            .ToList();
        if (groups.Count == 0) return listings.Where(_ => false);

        Expression<Func<Listing, bool>>? any = null;
        foreach (var (ids, statuses) in groups)
        {
            Expression<Func<Listing, bool>> one = l => ids.Contains(l.SourceId) && statuses.Contains(l.StandardStatus);
            any = any is null ? one : Or(any, one);
        }
        return listings.Where(any!);
    }

    private static Expression<Func<Listing, bool>> Or(Expression<Func<Listing, bool>> a, Expression<Func<Listing, bool>> b)
    {
        var parameter = a.Parameters[0];
        var right = new ReplaceParameter(b.Parameters[0], parameter).Visit(b.Body)!;
        return Expression.Lambda<Func<Listing, bool>>(Expression.OrElse(a.Body, right), parameter);
    }

    private sealed class ReplaceParameter(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : base.VisitParameter(node);
    }

    private static IQueryable<Listing> Apply(IQueryable<Listing> l, SearchQuery q)
    {
        if (!string.IsNullOrWhiteSpace(q.Q))
        {
            // City, ZIP, subdivision or the start of an address; an address that is withheld online is never matched.
            var text = q.Q.Trim();
            l = l.Where(x => x.City == text || x.PostalCode == text || x.SubdivisionName == text || x.ListingId == text
                || x.SubdivisionName!.StartsWith(text)
                || x.InternetAddressDisplayYN && ((x.StreetNumber + " " + x.StreetName).StartsWith(text) || x.UnparsedAddress!.StartsWith(text)));
        }
        if (q.City.Count > 0) { var cities = q.City.ToList(); l = l.Where(x => cities.Contains(x.City!)); }
        if (q.Zip.Count > 0) { var zips = q.Zip.ToList(); l = l.Where(x => zips.Contains(x.PostalCode!)); }
        if (q.MinPrice is { } min) l = l.Where(x => x.ListPrice >= min);
        if (q.MaxPrice is { } max) l = l.Where(x => x.ListPrice <= max);
        if (q.Beds is { } beds) l = l.Where(x => x.BedroomsTotal >= beds);
        if (q.Baths is { } baths) l = l.Where(x => x.BathroomsTotalDecimal >= baths);
        if (q.Type.Count > 0) { var types = q.Type.ToList(); l = l.Where(x => types.Contains(x.TypeBucket)); }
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
