using System.Net;
using System.Xml.Linq;
using AngleSharp.Html.Parser;
using ListingSearch.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace ListingSearch.Tests;

/// <summary>sitemap.xml, robots.txt and the robots meta on a launched site (L16 4.3 and 4.4).</summary>
public sealed class SitemapTests : IAsyncLifetime
{
    private const string RealHost = "real.test", SecondHost = "second.real.test", OtherHost = "other.real.test";
    private readonly ProductionSearchFactory _unlaunched = new();
    private ProductionSearchFactory _launched = null!;
    private static readonly XNamespace Ns = "http://www.sitemaps.org/schemas/sitemap/0.9";

    public async Task InitializeAsync()
    {
        await _unlaunched.SyncAsync();
        _launched = new ProductionSearchFactory(new Dictionary<string, string?> { ["Indexing:LaunchApproved"] = "true", ["Tenancy:PlatformHosts:0"] = "platform.real.test", ["Admin:Hosts:0"] = "admin.real.test" },
            existingDatabase: _unlaunched.DatabaseName, keyPath: _unlaunched.KeyPath, mediaPath: _unlaunched.MediaPath);
        await _launched.WithDbAsync(async db =>
        {
            var real = new ListingSource { Code = "real-feed", Name = "Real MLS", ProviderKind = ListingProviderKind.Sample, Enabled = true, DisplayableStatuses = "Active", LastSuccessfulSyncUtc = DateTime.UtcNow };
            var other = new ListingSource { Code = "other-feed", Name = "Other MLS", ProviderKind = ListingProviderKind.Sample, Enabled = true, DisplayableStatuses = "Active", LastSuccessfulSyncUtc = DateTime.UtcNow };
            db.ListingSources.AddRange(real, other);
            var tenant = new Tenant { Key = "real", Name = "Real Realty", Status = TenantStatus.Active };
            tenant.Domains.Add(new TenantDomain { Host = RealHost, IsPrimary = true });
            tenant.Domains.Add(new TenantDomain { Host = SecondHost, IsPrimary = false });
            var rival = new Tenant { Key = "rival", Name = "Rival Realty", Status = TenantStatus.Active };
            rival.Domains.Add(new TenantDomain { Host = OtherHost, IsPrimary = true });
            db.Tenants.AddRange(tenant, rival);
            await db.SaveChangesAsync();
            db.TenantSources.Add(new TenantSource { TenantId = tenant.Id, SourceId = real.Id });
            db.TenantSources.Add(new TenantSource { TenantId = rival.Id, SourceId = other.Id });
            db.Listings.AddRange(
                Row(real.Id, "R-1", city: "Houma", modified: new DateTime(2026, 11, 15, 23, 30, 0, DateTimeKind.Utc)),
                Row(real.Id, "R-2", city: "Thibodaux", modified: new DateTime(2026, 11, 20, 8, 0, 0, DateTimeKind.Utc), addressVisible: false),
                Row(real.Id, "R-RENT", city: "Houma", modified: new DateTime(2026, 11, 21, 8, 0, 0, DateTimeKind.Utc), bucket: "rental"),
                Row(real.Id, "R-REMOVED", city: "Houma", removed: true),
                Row(real.Id, "R-NOWEB", city: "Houma", entireListing: false),
                Row(real.Id, "R-SOLD", city: "Gonzales", status: "Closed"),
                Row(other.Id, "RIVAL-1", city: "Rivalton"));
            await db.SaveChangesAsync();
            return 0;
        });
    }

    public Task DisposeAsync()
    {
        _launched.Dispose();
        _unlaunched.Dispose();
        return Task.CompletedTask;
    }

    private static Listing Row(int sourceId, string id, string city, DateTime? modified = null, string status = "Active", string bucket = "house", bool addressVisible = true, bool removed = false, bool entireListing = true) => new()
    {
        SourceId = sourceId, ListingKey = "K-" + id, ListingId = id, StandardStatus = status, PropertyType = "Residential", TypeBucket = bucket, ListPrice = 150000, OriginalListPrice = 150000,
        OnMarketDate = modified ?? DateTime.UtcNow, ModificationTimestamp = modified ?? DateTime.UtcNow, City = city, StateOrProvince = "LA", PostalCode = "70360", StreetNumber = "1", StreetName = "Main St",
        InternetAddressDisplayYN = addressVisible, InternetEntireListingDisplayYN = entireListing, Removed = removed, AddressSlug = "1-main-st", FirstSeenUtc = DateTime.UtcNow, LastSeenUtc = DateTime.UtcNow
    };

    private static List<(string Loc, string? LastMod)> Entries(string xml) =>
        XDocument.Parse(xml).Root!.Elements(Ns + "url").Select(u => (u.Element(Ns + "loc")!.Value, u.Element(Ns + "lastmod")?.Value)).ToList();

    [Fact]
    public async Task It_is_a_404_unless_the_site_may_be_indexed()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await _unlaunched.ClientFor().GetAsync("/sitemap.xml")).StatusCode);   // sample tenant, unlaunched
        Assert.Equal(HttpStatusCode.NotFound, (await _launched.ClientFor().GetAsync("/sitemap.xml")).StatusCode);   // sample tenant stays closed when launched
        Assert.Equal(HttpStatusCode.NotFound, (await _launched.ClientFor("admin.real.test").GetAsync("/sitemap.xml")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _launched.ClientFor("platform.real.test").GetAsync("/sitemap.xml?account=real")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _launched.ClientFor(SecondHost).GetAsync("/sitemap.xml")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _unlaunched.ClientFor(RealHost).GetAsync("/sitemap.xml")).StatusCode);
    }

    [Fact]
    public async Task A_launched_tenant_lists_its_pages_and_visible_listings_with_the_modification_date()
    {
        var response = await _launched.ClientFor(RealHost).GetAsync("/sitemap.xml");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/xml", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("public, max-age=3600", response.Headers.CacheControl!.ToString());
        var entries = Entries(await response.Content.ReadAsStringAsync());
        var urls = entries.Select(e => e.Loc).ToList();
        Assert.Equal(
        [
            "https://real.test/", "https://real.test/search", "https://real.test/search?type=rental", "https://real.test/search?city=Houma", "https://real.test/search?city=Thibodaux",
            "https://real.test/listing/R-RENT", "https://real.test/listing/R-2", "https://real.test/listing/R-1"
        ], urls);
        Assert.Equal("2026-11-15", entries.Single(e => e.Loc.EndsWith("/R-1")).LastMod);
        Assert.Equal("2026-11-20", entries.Single(e => e.Loc.EndsWith("/R-2")).LastMod);
        Assert.Null(entries.First().LastMod);
        // Nothing removed, opted out, not displayable, or another tenant's; no admin, platform or account addresses.
        Assert.DoesNotContain(urls, u => u.Contains("R-REMOVED") || u.Contains("R-NOWEB") || u.Contains("R-SOLD") || u.Contains("RIVAL") || u.Contains("Gonzales") || u.Contains("Rivalton") || u.Contains("account="));
    }

    [Fact]
    public async Task Another_tenant_has_its_own_sitemap()
    {
        var urls = Entries(await _launched.ClientFor(OtherHost).GetStringAsync("/sitemap.xml")).Select(e => e.Loc).ToList();
        Assert.Contains("https://other.real.test/listing/RIVAL-1", urls);
        Assert.DoesNotContain(urls, u => u.Contains("R-1") || u.Contains("real.test/listing/R-"));
    }

    [Fact]
    public async Task Robots_txt_adds_the_inquiry_prefix_and_the_sitemap_line_only_when_indexable()
    {
        Assert.Equal("User-agent: *\nDisallow: /\n", (await _unlaunched.ClientFor().GetStringAsync("/robots.txt")).Replace("\r\n", "\n"));
        Assert.Equal("User-agent: *\nDisallow: /admin\nDisallow: /account\nDisallow: /internal\nDisallow: /api/\nDisallow: /my/\nDisallow: /inquiry/\nSitemap: https://real.test/sitemap.xml\n",
            (await _launched.ClientFor(RealHost).GetStringAsync("/robots.txt")).Replace("\r\n", "\n"));
        Assert.Equal("User-agent: *\nDisallow: /\n", (await _launched.ClientFor(SecondHost).GetStringAsync("/robots.txt")).Replace("\r\n", "\n"));
    }

    [Fact]
    public async Task On_a_launched_site_filtered_gone_and_thank_you_pages_say_noindex_follow_and_the_default_ones_say_nothing()
    {
        var client = _launched.ClientFor(RealHost);
        async Task<List<string?>> Robots(string path) =>
            new HtmlParser().ParseDocument(await (await client.GetAsync(path)).Content.ReadAsStringAsync()).QuerySelectorAll("meta[name=robots]").Select(m => m.GetAttribute("content")).ToList();

        Assert.Empty(await Robots("/"));
        Assert.Empty(await Robots("/search"));
        Assert.Empty(await Robots("/search?city=Houma"));
        Assert.Empty(await Robots("/search?type=rental"));
        Assert.Empty(await Robots("/search?city=Houma&view=grid"));
        Assert.Empty(await Robots("/listing/R-1"));
        Assert.Equal(["noindex, follow"], await Robots("/search?minPrice=100000"));
        Assert.Equal(["noindex, follow"], await Robots("/search?city=Houma,Thibodaux"));
        Assert.Equal(["noindex, follow"], await Robots("/search?sort=price-asc"));
        Assert.Equal(["noindex, follow"], await Robots("/inquiry/sent?listing=R-1"));
        Assert.Equal(["noindex, follow"], await Robots("/no-such-page"));
        Assert.Equal(["noindex, follow"], await Robots("/listing/R-REMOVED"));
        Assert.Equal(["noindex, follow"], await Robots("/listing/NO-SUCH"));
        var canonical = new HtmlParser().ParseDocument(await client.GetStringAsync("/search?city=Houma&view=grid")).QuerySelector("link[rel=canonical]")!.GetAttribute("href");
        Assert.Equal("https://real.test/search?city=Houma", canonical);
    }

    [Fact]
    public async Task The_sitemap_is_kept_for_a_while()
    {
        var client = _launched.ClientFor(RealHost);
        var first = await client.GetStringAsync("/sitemap.xml");
        await _launched.WithDbAsync(async db => await db.Listings.Where(l => l.ListingId == "R-1").ExecuteDeleteAsync());
        Assert.Equal(first, await client.GetStringAsync("/sitemap.xml"));
    }
}

public class RateLimitTests : IClassFixture<SearchDataFactory>
{
    private readonly SearchDataFactory _f;

    public RateLimitTests(SearchDataFactory factory) => _f = factory;

    // The shipped limits (the test factories raise them for every other test).
    private HttpClient Client() => _f.ClientFor(SearchFixture.Host, new Dictionary<string, string?>
        { ["RateLimit:SearchPerMinute"] = "60", ["RateLimit:ListingPerMinute"] = "120", ["RateLimit:SitemapPerMinute"] = "10" });

    [Fact]
    public async Task The_61st_search_page_in_a_minute_is_a_429_and_assets_and_other_pages_are_not_limited()
    {
        var client = Client();
        for (var i = 0; i < 60; i++) Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/search")).StatusCode);
        var limited = await client.GetAsync("/search");
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal("600", limited.Headers.GetValues("Retry-After").Single());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/healthz")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/listing/FX-007")).StatusCode);   // its own counter
        for (var i = 0; i < 70; i++) Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/css/search.css")).StatusCode);
    }

    [Fact]
    public async Task Listing_pages_allow_120_a_minute_and_the_sitemap_10()
    {
        var client = Client();
        for (var i = 0; i < 120; i++) Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/listing/FX-007")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.GetAsync("/listing/FX-007")).StatusCode);
        for (var i = 0; i < 10; i++) Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/sitemap.xml")).StatusCode);   // not launched, but counted
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.GetAsync("/sitemap.xml")).StatusCode);
    }
}

/// <summary>Two tenants, every public route: nothing of the other tenant shows up (L16 4.8).</summary>
public class LeakSweepTests : IClassFixture<SearchDataFactory>
{
    private readonly SearchDataFactory _f;

    public LeakSweepTests(SearchDataFactory factory) => _f = factory;

    [Theory]
    [InlineData("/")]
    [InlineData("/search")]
    [InlineData("/search?q=Far")]
    [InlineData("/listing/OTHER-1")]
    [InlineData("/inquiry/sent?listing=OTHER-1")]
    [InlineData("/sitemap.xml")]
    [InlineData("/robots.txt")]
    [InlineData("/no-such-page")]
    public async Task The_first_tenants_site_never_shows_the_second_tenants_listings_name_or_leads(string path)
    {
        var response = await _f.ClientFor(SearchFixture.Host).GetAsync(path);
        var body = await response.Content.ReadAsStringAsync();
        foreach (var marker in new[] { "Elsewhere", "OTHER-1", "1 Far Way", "other.test", "99999", "Other MLS" }) Assert.DoesNotContain(marker, body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_post_to_a_tenant_without_a_lead_setup_is_a_404_and_stores_nothing()
    {
        var post = await _f.ClientFor(SearchFixture.OtherHost).PostAsync("/listing/OTHER-1", new FormUrlEncodedContent(new Dictionary<string, string> { ["Name"] = "Nobody" }));
        Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);
        Assert.Empty(await _f.WithDbAsync(db => db.Leads.ToListAsync()));
    }
}
