using System.Text;
using System.Xml;
using ListingSearch.Contract;
using ListingSearch.Web.Data;
using ListingSearch.Web.Listings;
using ListingSearch.Web.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace ListingSearch.Web.Common;

/// <summary>
/// <c>GET /sitemap.xml</c> (L16 4.4): the home page, the search pages worth indexing and every displayable listing, on the tenant's canonical origin. Built per tenant and kept for 15 minutes.
/// </summary>
public sealed class SiteMap(IDbContextFactory<SearchDbContext> factory, IMemoryCache cache, TenantSources sources, ListingSearchService search, TenantUrls urls, ILogger<SiteMap> logger)
{
    public const int MaxListings = 40_000;
    public static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(15);
    public const string Namespace = "http://www.sitemaps.org/schemas/sitemap/0.9";

    public async Task<string> GetAsync(TenantInfo tenant, CancellationToken ct = default) =>
        (await cache.GetOrCreateAsync("sitemap:" + tenant.Id, async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = CacheFor;
            return await BuildAsync(tenant, ct);
        }))!;

    private async Task<string> BuildAsync(TenantInfo tenant, CancellationToken ct)
    {
        var displayable = await sources.GetDisplayableAsync(ct);
        var ready = await sources.IsReadyAsync(ct);
        var entries = new List<(string Url, string? LastMod)> { (urls.Canonical("/"), null), (urls.CanonicalSearch(new SearchQuery()), null) };
        var listings = new List<(string Id, DateTime Modified)>();

        if (ready && displayable.Count > 0)
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            var visible = ListingVisibility.Visible(db.Listings.AsNoTracking(), displayable, s => s.DisplayableStatuses);
            if (await visible.AnyAsync(l => l.TypeBucket == "rental", ct)) entries.Add((urls.CanonicalSearch(new SearchQuery { Type = ["rental"] }), null));
            foreach (var city in await search.CitiesAsync(ct)) entries.Add((urls.CanonicalSearch(new SearchQuery { City = [city.City] }), null));

            var rows = await visible.OrderByDescending(l => l.ModificationTimestamp).Select(l => new { l.ListingId, l.ModificationTimestamp }).Take(MaxListings + 1).ToListAsync(ct);
            if (rows.Count > MaxListings) logger.LogWarning("The sitemap for tenant {Tenant} was cut at {Max} listings.", tenant.Key, MaxListings);
            listings = rows.Take(MaxListings).GroupBy(r => r.ListingId).Select(g => (g.Key, g.Max(r => r.ModificationTimestamp))).ToList();
        }
        foreach (var (id, modified) in listings) entries.Add((urls.CanonicalListing(id), modified.ToString("yyyy-MM-dd")));

        var builder = new StringBuilder();
        using (var writer = XmlWriter.Create(builder, new XmlWriterSettings { Indent = true, Encoding = new UTF8Encoding(false), OmitXmlDeclaration = true }))
        {
            writer.WriteStartElement("urlset", Namespace);
            foreach (var (url, lastMod) in entries)
            {
                writer.WriteStartElement("url");
                writer.WriteElementString("loc", url);
                if (lastMod is not null) writer.WriteElementString("lastmod", lastMod);
                writer.WriteEndElement();
            }
            writer.WriteEndElement();
        }
        return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" + builder;
    }
}
