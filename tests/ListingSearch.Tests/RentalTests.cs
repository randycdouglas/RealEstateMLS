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
