using AngleSharp.Html.Parser;
using ListingSearch.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace ListingSearch.Tests;

/// <summary><c>ours=1</c> selects the listings of the offices a tenant has recorded (L10-R).</summary>
public sealed class OursTests : IClassFixture<SearchDataFactory>, IAsyncLifetime
{
    private const string NoRentalsHost = "norentals.test";
    private readonly SearchDataFactory _factory;
    private readonly HttpClient _client;

    public OursTests(SearchDataFactory factory)
    {
        _factory = factory;
        _client = factory.ClientFor(SearchFixture.Host);
    }

    public async Task InitializeAsync() => await _factory.WithDbAsync(async db =>
    {
        if (await db.Listings.AnyAsync(l => l.ListingId == "FX-OWN-SALE")) return 0;
        Listing Row(string id, string office, string bucket, string type, decimal price, int daysAgo) => new()
        {
            SourceId = _factory.Data.SourceId, ListingKey = "KEY-" + id, ListingId = id, StandardStatus = "Active", PropertyType = type, TypeBucket = bucket,
            ListPrice = price, OriginalListPrice = price, OnMarketDate = SearchFixture.Now.AddDays(-daysAgo), ModificationTimestamp = SearchFixture.Now.AddDays(-daysAgo),
            StreetNumber = "9", StreetName = "Own St", City = "Houma", StateOrProvince = "LA", PostalCode = "70360", BedroomsTotal = 2, BathroomsTotalDecimal = 1,
            ListOfficeMlsId = office, InternetAddressDisplayYN = true, InternetEntireListingDisplayYN = true, AddressSlug = "9-own-st-houma-la-70360",
            FirstSeenUtc = SearchFixture.Now, LastSeenUtc = SearchFixture.Now
        };
        db.Listings.AddRange(
            Row("FX-OWN-SALE", "FX-OFF-1", "house", "Residential", 200000, 1),
            Row("FX-OWN-RENT", "FX-OFF-1", "rental", "Residential Lease", 1500, 1),
            Row("FX-OTHER-RENT", "ZZ-9", "rental", "Residential Lease", 1300, 2));
        var tenant = await db.Tenants.SingleAsync(t => t.Key == "searcher");
        tenant.OfficeMlsIds = "fx-off-1";   // the stored case differs from the listings' on purpose

        var second = new Tenant { Key = "norentals", Name = "No Rentals Realty", Status = TenantStatus.Active, OfficeMlsIds = "NOBODY-1" };
        second.Domains.Add(new TenantDomain { Host = NoRentalsHost, IsPrimary = true });
        db.Tenants.Add(second);
        await db.SaveChangesAsync();
        db.TenantSources.Add(new TenantSource { TenantId = second.Id, SourceId = _factory.Data.SourceId });
        await db.SaveChangesAsync();
        return 0;
    });

    public Task DisposeAsync() => Task.CompletedTask;

    private static async Task<AngleSharp.Html.Dom.IHtmlDocument> Get(HttpClient client, string url) => new HtmlParser().ParseDocument(await client.GetStringAsync(url));

    private static List<string> Ids(AngleSharp.Dom.IDocument doc) =>
        doc.QuerySelectorAll(".listing-card__link").Select(a => a.GetAttribute("href")!.Split('?')[0].Split('/')[2]).ToList();

    private static string Canonical(AngleSharp.Dom.IDocument doc) => doc.QuerySelector("link[rel=canonical]")!.GetAttribute("href")!;

    [Fact]
    public async Task Ours_keeps_only_the_recorded_offices_sales_ignoring_case()
    {
        var doc = await Get(_client, "/search?ours=1");
        Assert.Equal(["FX-OWN-SALE"], Ids(doc));
        Assert.Contains("Our listings", doc.Body!.TextContent);
        Assert.EndsWith("/search?ours=1", Canonical(doc));
    }

    [Fact]
    public async Task Ours_with_the_rental_type_keeps_only_the_own_rental_and_the_canonical_keeps_both()
    {
        var doc = await Get(_client, "/search?type=rental&ours=1");
        Assert.Equal(["FX-OWN-RENT"], Ids(doc));
        Assert.Contains("ours=1", Canonical(doc));
        Assert.Contains("type=rental", Canonical(doc));
        Assert.Equal("Rentals", doc.QuerySelector("h1")!.TextContent.Trim());
        Assert.Equal("1 rental", doc.QuerySelector(".results-count")!.TextContent.Trim());
    }

    [Fact]
    public async Task Without_ours_everything_shows()
    {
        var doc = await Get(_client, "/search?type=rental");
        Assert.Equal(["FX-OTHER-RENT", "FX-OWN-RENT"], Ids(doc).Order().ToList());
    }

    [Fact]
    public async Task A_tenant_with_no_office_ids_ignores_ours_and_the_chip_and_canonical_lose_it()
    {
        var doc = await Get(_factory.ClientFor(SearchFixture.OtherHost), "/search?ours=1");
        Assert.Equal(["OTHER-1"], Ids(doc));
        Assert.DoesNotContain("Our listings", doc.Body!.TextContent);
        Assert.DoesNotContain("ours", Canonical(doc));
        Assert.Null(doc.QuerySelector("input[name=ours]"));
    }

    [Fact]
    public async Task Ids_with_no_own_rental_say_so_and_offer_all_rentals()
    {
        var doc = await Get(_factory.ClientFor(NoRentalsHost), "/search?type=rental&ours=1");
        Assert.Empty(Ids(doc));
        Assert.Equal("No Rentals Realty has no rentals listed right now", doc.QuerySelector(".empty-results h2")!.TextContent.Trim());
        var link = doc.QuerySelectorAll(".empty-results a.button").Single(a => a.TextContent.Contains("See all rentals in the area"));
        Assert.Equal("/search?type=rental", link.GetAttribute("href"));
        Assert.Equal("No rentals", doc.QuerySelector(".results-count")!.TextContent.Trim());
        Assert.Contains(doc.QuerySelectorAll(".empty-results a.button"), a => a.TextContent.Contains("Clear filters"));
    }

    [Fact]
    public async Task Ids_with_no_matching_sales_offer_all_listings()
    {
        var doc = await Get(_factory.ClientFor(NoRentalsHost), "/search?ours=1");
        Assert.Equal("No Rentals Realty has no listings that match right now", doc.QuerySelector(".empty-results h2")!.TextContent.Trim());
        var link = doc.QuerySelectorAll(".empty-results a.button").Single(a => a.TextContent.Contains("See all listings"));
        Assert.Equal("/search", link.GetAttribute("href"));
    }
}
