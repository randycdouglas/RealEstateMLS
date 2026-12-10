using AngleSharp.Html.Parser;
using ListingSearch.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace ListingSearch.Tests;

/// <summary>Rentals (L10-S design change): out of the default for-sale results, shown under the Rental filter with a monthly price.</summary>
public sealed class RentalTests : IClassFixture<SearchDataFactory>, IAsyncLifetime
{
    private readonly SearchDataFactory _factory;
    private readonly HttpClient _client;

    public RentalTests(SearchDataFactory factory)
    {
        _factory = factory;
        _client = factory.ClientFor(SearchFixture.Host);
    }

    public async Task InitializeAsync() => await _factory.WithDbAsync(async db =>
    {
        if (await db.Listings.AnyAsync(l => l.ListingId == "FX-RENT-1")) return 0;
        Listing Rent(string id, decimal price, int daysAgo) => new()
        {
            SourceId = _factory.Data.SourceId, ListingKey = "KEY-" + id, ListingId = id, StandardStatus = "Active", PropertyType = "Residential Lease", TypeBucket = "rental",
            ListPrice = price, OriginalListPrice = price, OnMarketDate = SearchFixture.Now.AddDays(-daysAgo), ModificationTimestamp = SearchFixture.Now.AddDays(-daysAgo),
            StreetNumber = "12", StreetName = "Rent Rd", City = "Houma", StateOrProvince = "LA", PostalCode = "70360", BedroomsTotal = 2, BathroomsTotalDecimal = 1,
            InternetAddressDisplayYN = true, InternetEntireListingDisplayYN = true, AddressSlug = "12-rent-rd-houma-la-70360", FirstSeenUtc = SearchFixture.Now, LastSeenUtc = SearchFixture.Now
        };
        db.Listings.AddRange(Rent("FX-RENT-1", 1200, 1), Rent("FX-RENT-2", 1850, 2));
        await db.SaveChangesAsync();
        return 0;
    });

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<AngleSharp.Html.Dom.IHtmlDocument> Get(string url) => new HtmlParser().ParseDocument(await _client.GetStringAsync(url));

    private static List<string> Ids(AngleSharp.Dom.IDocument doc) =>
        doc.QuerySelectorAll(".listing-card__link").Select(a => a.GetAttribute("href")!.Split('?')[0].Split('/')[2]).ToList();

    [Fact]
    public async Task Default_results_leave_rentals_out()
    {
        var doc = await Get("/search?sort=newest");
        Assert.DoesNotContain(Ids(doc), id => id.StartsWith("FX-RENT"));
        Assert.DoesNotContain("/mo", string.Concat(doc.QuerySelectorAll(".listing-card__price").Select(p => p.TextContent)));
    }

    [Fact]
    public async Task The_rental_type_shows_only_rentals_with_a_monthly_price()
    {
        var doc = await Get("/search?type=rental");
        Assert.Equal(["FX-RENT-1", "FX-RENT-2"], Ids(doc).Order().ToList());
        var prices = doc.QuerySelectorAll(".listing-card__price").Select(p => p.TextContent.Trim()).Order().ToList();
        Assert.Equal(["$1,200/mo", "$1,850/mo"], prices);
    }

    [Fact]
    public async Task A_rental_detail_page_shows_the_monthly_price_and_a_sale_listing_does_not()
    {
        var rent = await Get("/listing/FX-RENT-1");
        Assert.StartsWith("$1,200/mo", rent.QuerySelector(".listing__price")!.TextContent.Trim());
        var sale = await Get("/listing/FX-007");
        Assert.DoesNotContain("/mo", sale.QuerySelector(".listing__price")!.TextContent);
    }
}

/// <summary>How a rental's price reads when the feed says how it is quoted (L10-R 2.6).</summary>
public sealed class RentDisplayTests : IClassFixture<SearchDataFactory>, IAsyncLifetime
{
    private readonly SearchDataFactory _factory;
    private readonly HttpClient _client;

    public RentDisplayTests(SearchDataFactory factory)
    {
        _factory = factory;
        _client = factory.ClientFor(SearchFixture.Host);
    }

    public async Task InitializeAsync() => await _factory.WithDbAsync(async db =>
    {
        if (await db.Listings.AnyAsync(l => l.ListingId == "FX-LEASE-YR")) return 0;
        Listing Lease(string id, decimal price, string type, string? frequency, int daysAgo) => new()
        {
            SourceId = _factory.Data.SourceId, ListingKey = "KEY-" + id, ListingId = id, StandardStatus = "Active", PropertyType = type, TypeBucket = "rental",
            ListPrice = price, OriginalListPrice = price, OnMarketDate = SearchFixture.Now.AddDays(-daysAgo), ModificationTimestamp = SearchFixture.Now.AddDays(-daysAgo),
            StreetNumber = "5", StreetName = "Lease Ln", City = "Houma", StateOrProvince = "LA", PostalCode = "70360", LeaseAmountFrequency = frequency,
            InternetAddressDisplayYN = true, InternetEntireListingDisplayYN = true, AddressSlug = "5-lease-ln-houma-la-70360", FirstSeenUtc = SearchFixture.Now, LastSeenUtc = SearchFixture.Now
        };
        db.Listings.AddRange(Lease("FX-LEASE-YR", 23, "Commercial Lease", "Annually", 1), Lease("FX-LEASE-BLANK", 23, "Commercial Lease", null, 2));
        await db.SaveChangesAsync();
        return 0;
    });

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task A_commercial_rate_reads_per_square_foot_and_yearly_only_when_the_feed_says_so()
    {
        var doc = new HtmlParser().ParseDocument(await _client.GetStringAsync("/search?type=rental&sort=price-asc"));
        var prices = doc.QuerySelectorAll(".listing-card__price").Select(p => p.TextContent.Trim()).ToList();
        Assert.Equal(["$23/sq ft", "$23/sq ft/yr"], prices.OrderBy(p => p.Length).ToList());
        Assert.Equal("Rentals", doc.QuerySelector("h1")!.TextContent.Trim());
        Assert.StartsWith("Rentals", doc.QuerySelector("title")!.TextContent);
        Assert.Equal("2 rentals", doc.QuerySelector(".results-count")!.TextContent.Trim());
    }

    [Fact]
    public async Task The_detail_page_and_og_title_use_the_same_text()
    {
        var doc = new HtmlParser().ParseDocument(await _client.GetStringAsync("/listing/FX-LEASE-YR"));
        Assert.StartsWith("$23/sq ft/yr", doc.QuerySelector(".listing__price")!.TextContent.Trim());
        Assert.EndsWith("$23/sq ft/yr", doc.QuerySelector("meta[property='og:title']")!.GetAttribute("content"));
    }
}
