using System.Linq.Expressions;
using ListingSearch.Web.Data;

namespace ListingSearch.Web.Listings;

/// <summary>
/// The source and compliance filter shared by results and detail (LS 6, 8): only the tenant's own sources, only listings the seller allows online and the feed
/// still carries, and only statuses the listing's source may display (further narrowed by whatever the caller asks for).
/// </summary>
public static class ListingVisibility
{
    /// <param name="statusesFor">The <c>StandardStatus</c> values wanted for a source; sources that end up with none contribute nothing.</param>
    public static IQueryable<Listing> Visible(IQueryable<Listing> listings, IReadOnlyList<SourceView> tenantSources, Func<SourceView, IEnumerable<string>> statusesFor)
    {
        listings = listings.Where(l => !l.Removed && l.InternetEntireListingDisplayYN);

        // Sources that allow the same statuses share one predicate.
        var groups = tenantSources
            .Select(s => (s.Id, Statuses: statusesFor(s).ToList()))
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
}
