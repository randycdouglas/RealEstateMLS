using System.Net;
using System.Text.Json.Nodes;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using ListingSearch.Contract;
using ListingSearch.Web.Common;
using ListingSearch.Web.Listings;

namespace ListingSearch.Tests;

/// <summary>Which search pages an indexable site offers to crawlers (L16 4.3).</summary>
public class SearchIndexingTests
{
    [Theory]
    [InlineData("", true)]
    [InlineData("city=Houma", true)]
    [InlineData("type=rental", true)]
    [InlineData("city=Houma&type=rental", true)]
    [InlineData("view=grid", true)]
    [InlineData("view=map&city=Houma", true)]
    [InlineData("account=searcher", true)]
    [InlineData("city=Houma,Thibodaux", false)]
    [InlineData("type=house,condo", false)]
    [InlineData("zip=70360", false)]
    [InlineData("q=oak", false)]
    [InlineData("minPrice=100000", false)]
    [InlineData("beds=3", false)]
    [InlineData("status=sold", false)]
    [InlineData("features=pool", false)]
    [InlineData("ours=1", false)]
    [InlineData("open=1", false)]
    [InlineData("sort=price-asc", false)]
    [InlineData("page=2", false)]
    [InlineData("city=Houma&page=2", false)]
    [InlineData("city=Houma&maxPrice=200000", false)]
    public void Only_the_default_search_with_at_most_one_city_and_one_type_is_indexable(string query, bool expected) =>
        Assert.Equal(expected, SearchIndexing.IsIndexable(SearchQuery.Parse(query)));
}

public class ListingJsonLdTests
{
    private static ListingDetailModel Model(string? street = "106 Oak St", bool withheld = false, double? lat = 29.6, double? lon = -90.7, string? office = "Example Realty") =>
        new("FX-007", "slug", 106000m, "Active", withheld, street, "Houma, LA 70360", "Houma", 3, 2m, 1560, 0.26m, 1966, [], null, lat, lon, [], [], [],
            office is null ? AttributionModel.None : new AttributionModel(office, null, null), "MLS #", false, "$106,000", false, "fixture", new DateTime(2026, 11, 2));

    [Fact]
    public void The_description_carries_only_what_the_page_shows()
    {
        var json = JsonNode.Parse(ListingJsonLd.Build(Model(), "https://search.test/listing/FX-007", "106 Oak St, Houma", "https://search.test/media/a.jpg"))!;
        Assert.Equal("RealEstateListing", json["@type"]!.GetValue<string>());
        Assert.Equal("https://search.test/listing/FX-007", json["url"]!.GetValue<string>());
        Assert.Equal("2026-11-02", json["datePosted"]!.GetValue<string>());
        Assert.Equal("https://search.test/media/a.jpg", json["image"]!.GetValue<string>());
        var home = json["mainEntity"]!;
        Assert.Equal("Residence", home["@type"]!.GetValue<string>());
        Assert.Equal("106 Oak St", home["address"]!["streetAddress"]!.GetValue<string>());
        Assert.Equal(29.6, home["geo"]!["latitude"]!.GetValue<double>());
        Assert.Equal(3, home["numberOfBedrooms"]!.GetValue<int>());
        Assert.Equal(1560, home["floorSize"]!["value"]!.GetValue<int>());
        var offer = json["offers"]!;
        Assert.Equal(106000m, offer["price"]!.GetValue<decimal>());
        Assert.Equal("USD", offer["priceCurrency"]!.GetValue<string>());
        Assert.Equal("Example Realty", offer["offeredBy"]!["name"]!.GetValue<string>());
    }

    [Fact]
    public void A_withheld_address_has_no_address_and_no_coordinates_and_no_office_means_no_offeredBy()
    {
        var json = JsonNode.Parse(ListingJsonLd.Build(Model(street: null, withheld: true, lat: null, lon: null, office: null), "https://x.test/listing/1", "Address withheld", null))!;
        var home = json["mainEntity"]!.AsObject();
        Assert.False(home.ContainsKey("address"));
        Assert.False(home.ContainsKey("geo"));
        Assert.False(json["offers"]!.AsObject().ContainsKey("offeredBy"));
        Assert.False(json.AsObject().ContainsKey("image"));
    }

    [Fact]
    public void Angle_brackets_are_escaped_so_no_value_can_close_the_script_element()
    {
        var text = ListingJsonLd.Build(Model(street: "</script><script>alert(1)</script>"), "https://x.test/listing/1", "</script>", null);
        Assert.DoesNotContain("<", text);
        Assert.DoesNotContain(">", text);
    }
}

public class SeoPageTests : IClassFixture<SearchDataFactory>
{
    private readonly SearchDataFactory _f;

    public SeoPageTests(SearchDataFactory factory) => _f = factory;

    private async Task<IHtmlDocument> GetAsync(string url)
    {
        var response = await _f.ClientFor(SearchFixture.Host).GetAsync(url);
        return new HtmlParser().ParseDocument(await response.Content.ReadAsStringAsync());
    }

    private static string? Meta(IHtmlDocument doc, string name) => doc.QuerySelector($"meta[name='{name}']")?.GetAttribute("content");

    [Fact]
    public async Task The_home_page_description_names_the_count_and_the_three_biggest_cities()
    {
        var doc = await GetAsync("/");
        Assert.Equal("Search 63 homes for sale in Houma, Thibodaux and nearby with Searcher Realty.", Meta(doc, "description"));
        Assert.Single(doc.QuerySelectorAll("meta[name=description]"));
    }

    [Fact]
    public async Task One_city_puts_the_city_in_the_title_heading_and_description_and_later_pages_say_so()
    {
        var doc = await GetAsync("/search?city=Houma");
        Assert.Equal("Homes for sale in Houma · Searcher Realty", doc.QuerySelector("title")!.TextContent);
        Assert.Equal("Homes for sale in Houma", doc.QuerySelector("h1")!.TextContent);
        Assert.Equal("Browse 62 homes for sale in Houma with Searcher Realty.", Meta(doc, "description"));

        var page2 = await GetAsync("/search?city=Houma&page=2");
        Assert.Equal("Homes for sale in Houma · page 2 · Searcher Realty", page2.QuerySelector("title")!.TextContent);

        var plain = await GetAsync("/search");
        Assert.Equal("Homes for sale · Searcher Realty", plain.QuerySelector("title")!.TextContent);
        Assert.Equal("Homes for sale", plain.QuerySelector("h1")!.TextContent);
        Assert.Equal("Browse 63 homes for sale with Searcher Realty.", Meta(plain, "description"));
        var two = await GetAsync("/search?city=Houma,Thibodaux");
        Assert.Equal("Homes for sale", two.QuerySelector("h1")!.TextContent);
    }

    [Fact]
    public async Task The_canonical_search_link_drops_only_the_layout_choice()
    {
        var doc = await GetAsync("/search?city=Houma&view=grid");
        Assert.Equal("https://search.test/search?city=Houma", doc.QuerySelector("link[rel=canonical]")!.GetAttribute("href"));
    }

    [Fact]
    public async Task A_listing_page_has_a_title_with_price_a_description_twitter_card_and_json_ld_that_matches_the_page()
    {
        var doc = await GetAsync("/listing/FX-007");
        Assert.Equal("106 Oak St, Houma · $106,000 · Searcher Realty", doc.QuerySelector("title")!.TextContent);
        Assert.StartsWith("A bright three bedroom home", Meta(doc, "description"));
        Assert.Equal("summary_large_image", Meta(doc, "twitter:card"));
        var script = Assert.Single(doc.QuerySelectorAll("script[type='application/ld+json']"));
        var json = JsonNode.Parse(script.TextContent)!;
        Assert.Equal("RealEstateListing", json["@type"]!.GetValue<string>());
        Assert.Equal("https://search.test/listing/FX-007", json["url"]!.GetValue<string>());
        Assert.Equal(106000m, json["offers"]!["price"]!.GetValue<decimal>());
        Assert.Equal("106 Oak St", json["mainEntity"]!["address"]!["streetAddress"]!.GetValue<string>());
        Assert.Equal("https://photos.example.test/FX-007-a.jpg", json["image"]!.GetValue<string>());
        // Only one script element without a src, and it is the data block.
        Assert.All(doc.QuerySelectorAll("script").Where(s => s.GetAttribute("src") is null), s => Assert.Equal("application/ld+json", s.GetAttribute("type")));
    }

    [Fact]
    public async Task A_withheld_listing_has_no_address_or_coordinates_in_its_json_ld()
    {
        var doc = await GetAsync("/listing/FX-WITHHELD");
        var script = Assert.Single(doc.QuerySelectorAll("script[type='application/ld+json']"));
        Assert.DoesNotContain("Secret", script.TextContent);
        var home = JsonNode.Parse(script.TextContent)!["mainEntity"]!.AsObject();
        Assert.False(home.ContainsKey("address"));
        Assert.False(home.ContainsKey("geo"));
        Assert.Equal("Address withheld, Houma · $175,000 · Searcher Realty", doc.QuerySelector("title")!.TextContent);
    }

    [Fact]
    public async Task The_first_photo_is_high_priority_and_the_rest_decode_asynchronously_and_the_photo_host_is_preconnected()
    {
        var doc = await GetAsync("/listing/FX-007");
        var images = doc.QuerySelectorAll(".gallery__image").ToList();
        Assert.Equal("high", images[0].GetAttribute("fetchpriority"));
        Assert.Null(images[0].GetAttribute("decoding"));
        Assert.All(images.Skip(1), i => { Assert.Equal("async", i.GetAttribute("decoding")); Assert.Equal("lazy", i.GetAttribute("loading")); Assert.Null(i.GetAttribute("fetchpriority")); });
        Assert.Equal("https://photos.example.test", doc.QuerySelector("link[rel=preconnect]")!.GetAttribute("href"));

        var results = await GetAsync("/search");
        var cards = results.QuerySelectorAll(".listing-card__photo img").ToList();
        Assert.Equal(["eager", "eager", "lazy"], cards.Take(3).Select(i => i.GetAttribute("loading")).ToList());
        Assert.Equal("https://photos.example.test", results.QuerySelector("link[rel=preconnect]")!.GetAttribute("href"));
    }

    [Fact]
    public async Task A_listing_the_tenant_once_had_is_gone_with_410_and_nothing_else_is()
    {
        var client = _f.ClientFor(SearchFixture.Host);
        foreach (var id in new[] { "FX-REMOVED", "FX-NOWEB", "FX-SOLD" })
        {
            var response = await client.GetAsync("/listing/" + id);
            Assert.Equal(HttpStatusCode.Gone, response.StatusCode);
            var doc = new HtmlParser().ParseDocument(await response.Content.ReadAsStringAsync());
            Assert.Equal("This listing is no longer available", doc.QuerySelector("h1")!.TextContent);
            Assert.Contains("It may have sold or been taken off the market.", doc.Body!.TextContent);
            Assert.Equal("Search homes", doc.QuerySelector("main a.button")!.TextContent);
            Assert.DoesNotContain(" Pl", doc.QuerySelector("main")!.TextContent);
            Assert.DoesNotContain("Houma", doc.QuerySelector("main")!.TextContent);
            Assert.Null(doc.QuerySelector("#inquiry"));
        }
        // Unknown, and another tenant's listing: plain 404.
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/listing/NO-SUCH")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/listing/OTHER-1")).StatusCode);
        var other = _f.ClientFor(SearchFixture.OtherHost);
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync("/listing/OTHER-1")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync("/listing/FX-SOLD")).StatusCode);
    }

    [Fact]
    public async Task The_status_page_for_a_direct_visit_is_a_plain_404()
    {
        var response = await _f.ClientFor(SearchFixture.Host).GetAsync("/not-found");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
