using ListingSearch.Contract;

namespace ListingSearch.Web.Common;

/// <summary>Which search pages an indexable site lets crawlers index (L16 4.3). Pure.</summary>
public static class SearchIndexing
{
    /// <summary>
    /// True only for the default search, optionally narrowed by at most one city and/or at most one type: no other filter, the default sort, page 1.
    /// The layout (<c>view</c>), the account key and the return link never change the answer.
    /// </summary>
    public static bool IsIndexable(SearchQuery query) =>
        query.City.Count <= 1 && query.Type.Count <= 1
        && !(query with { City = [], Type = [] }).HasFilters
        && query.Sort == "newest" && query.Page == 1;
}
