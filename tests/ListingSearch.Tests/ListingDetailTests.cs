using System.Net;
using AngleSharp.Html.Parser;
using ListingSearch.Web.Listings;

namespace ListingSearch.Tests;

public class ListingDetailTests : IClassFixture<SearchDataFactory>
{
    private readonly SearchDataFactory _factory;
    private readonly HttpClient _client;

    public ListingDetailTests(SearchDataFactory factory)
    {
        _factory = factory;
        _client = factory.ClientFor(SearchFixture.Host);
    }

    private static AngleSharp.Html.Dom.IHtmlDocument Parse(string html) => new HtmlParser().ParseDocument(html);

    private async Task<(HttpStatusCode Status, AngleSharp.Html.Dom.IHtmlDocument Doc)> Fetch(string url, HttpClient? client = null, string? referer = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (referer is not null) request.Headers.Referrer = new Uri(referer);
        var response = await (client ?? _client).SendAsync(request);
        return (response.StatusCode, Parse(await response.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task A_listing_shows_address_price_status_mls_number_and_key_facts()
    {
        var (status, doc) = await Fetch("/listing/FX-007/106-oak-st-houma-la-70360");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("106 Oak St", doc.QuerySelector("h1")!.TextContent);
        Assert.Equal("Houma, LA 70360", doc.QuerySelector(".listing__city")!.TextContent);
        Assert.StartsWith("$106,000", doc.QuerySelector(".listing__price")!.TextContent.Trim());
        Assert.Equal("Active", doc.QuerySelector(".listing__price .badge")!.TextContent);
        Assert.Equal("MLS # FX-007", doc.QuerySelector(".listing__mls")!.TextContent);
        var facts = doc.QuerySelectorAll(".key-facts__item").Select(li => li.TextContent.Trim()).ToList();
        Assert.Equal(["3 bedrooms", "2 bathrooms", "1,560 sq ft", "0.26 acres", "1966 built"], facts);
        Assert.Equal("106 Oak St, Houma · $106,000 · Searcher Realty", doc.QuerySelector("title")!.TextContent);
    }

    [Fact]
    public async Task The_slug_is_decorative_and_the_canonical_link_never_varies_with_it()
    {
        foreach (var url in new[] { "/listing/FX-007", "/listing/FX-007/106-oak-st-houma-la-70360", "/listing/FX-007/whatever-you-like", "/listing/fx-007" })
        {
            var (status, doc) = await Fetch(url);
            Assert.Equal(HttpStatusCode.OK, status);
            Assert.Equal("106 Oak St", doc.QuerySelector("h1")!.TextContent);
            Assert.Equal("https://search.test/listing/FX-007", Assert.Single(doc.QuerySelectorAll("link[rel=canonical]")).GetAttribute("href"));
        }
    }

    [Fact]
    public async Task Photos_are_all_in_the_page_in_order_with_alt_text_and_the_gallery_module_is_loaded_from_a_file()
    {
        var (_, doc) = await Fetch("/listing/FX-007");
        var images = doc.QuerySelectorAll(".gallery__list .gallery__item img").ToList();
        Assert.Equal(["https://photos.example.test/FX-007-a.jpg", "https://photos.example.test/FX-007-b.jpg", "https://photos.example.test/FX-007-c.jpg"], images.Select(i => i.GetAttribute("src")).ToList());
        Assert.Equal(["Front of the house", "106 Oak St, photo 2 of 3", "106 Oak St, photo 3 of 3"], images.Select(i => i.GetAttribute("alt")).ToList());
        Assert.All(images, i => Assert.NotNull(i.GetAttribute("width")));
        Assert.Equal("eager", images[0].GetAttribute("loading"));
        Assert.Empty(doc.QuerySelectorAll("[hidden]"));
        var scripts = doc.QuerySelectorAll("script[src]").ToList();   // the JSON-LD data block has no src (L16)
        var module = Assert.Single(scripts);
        Assert.Equal("module", module.GetAttribute("type"));
        Assert.Contains("js/gallery", module.GetAttribute("src"));
        Assert.Equal("", module.TextContent);
        Assert.NotNull(doc.QuerySelector("[data-gallery][aria-label]"));

        var script = await _client.GetAsync(module.GetAttribute("src"));
        Assert.Equal(HttpStatusCode.OK, script.StatusCode);
        Assert.Contains("javascript", script.Content.Headers.ContentType!.MediaType);
        var text = await script.Content.ReadAsStringAsync();
        Assert.Contains("ArrowLeft", text);
        Assert.Contains("aria-label", text);
    }

    [Fact]
    public async Task A_listing_with_no_photos_says_so_and_loads_no_script_need()
    {
        var (status, doc) = await Fetch("/listing/FX-LAND");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("No photos available", doc.QuerySelector(".gallery")!.TextContent);
        Assert.Empty(doc.QuerySelectorAll(".gallery img"));
    }

    [Fact]
    public async Task Remarks_open_houses_tags_and_detail_sections_are_shown()
    {
        var (_, doc) = await Fetch("/listing/FX-007");
        Assert.Contains("A bright three bedroom home near the bayou.", doc.QuerySelector(".listing__remarks")!.TextContent);
        Assert.Contains("Well kept & ready to move in.", doc.QuerySelector(".listing__remarks")!.TextContent);
        Assert.Equal(["Waterfront", "Private pool"], doc.QuerySelectorAll(".tag").Select(t => t.TextContent).ToList());

        var houses = doc.QuerySelectorAll(".open-houses__item").ToList();
        var oh = Assert.Single(houses);
        Assert.Contains("Refreshments served", oh.TextContent);

        var sections = doc.QuerySelectorAll(".listing__section").Select(s => s.QuerySelector("h2")!.TextContent).ToList();
        Assert.Equal(["About this home", "Open houses", "Property facts", "Interior", "Exterior and construction", "Schools", "Land and flood", "Location"], sections);
        string Row(string section, string label) => doc.QuerySelectorAll(".listing__section").First(s => s.QuerySelector("h2")!.TextContent == section)
            .QuerySelectorAll(".detail-list__row").First(r => r.QuerySelector("dt")!.TextContent == label).QuerySelector("dd")!.TextContent;
        Assert.Equal("Central Air", Row("Interior", "Cooling"));
        Assert.Equal("Metal", Row("Exterior and construction", "Roof"));
        Assert.Equal("Sample Elementary", Row("Schools", "Elementary school"));
        Assert.Equal("X", Row("Land and flood", "Flood zone"));
        Assert.Equal("FX-007", Row("Property facts", "MLS number"));
        Assert.Equal("$1,800", Row("Property facts", "Annual taxes"));
    }

    [Fact]
    public async Task Open_houses_are_shown_in_central_time()
    {
        // The fixture's open house runs 17:00 to 19:00 UTC, which is 11:00 AM to 1:00 PM in standard time and 12:00 PM to 2:00 PM in daylight time.
        var (_, doc) = await Fetch("/listing/FX-007");
        var text = doc.QuerySelector(".open-houses__when")!.TextContent;
        Assert.True(text.EndsWith("11:00 AM to 1:00 PM") || text.EndsWith("12:00 PM to 2:00 PM"), text);
        Assert.Matches(@"^(Monday|Tuesday|Wednesday|Thursday|Friday|Saturday|Sunday), \w{3} \d{1,2}, ", text);
    }

    [Fact]
    public async Task The_map_link_points_at_openstreetmap_with_coordinates()
    {
        var (_, doc) = await Fetch("/listing/FX-007");
        var link = doc.QuerySelectorAll("a").Single(a => a.TextContent.StartsWith("View on map"));
        Assert.Equal("View on map (opens in a new tab)", link.TextContent);
        Assert.Equal("https://www.openstreetmap.org/?mlat=29.6&mlon=-90.7#map=16/29.6/-90.7", link.GetAttribute("href"));
        Assert.Equal("noopener noreferrer", link.GetAttribute("rel"));
        Assert.Equal("_blank", link.GetAttribute("target"));
        var frame = doc.QuerySelectorAll("iframe").Single();
        Assert.Equal(ListingText.MapEmbedUrl(29.6, -90.7), frame.GetAttribute("src"));
        Assert.Equal("Map of the property location", frame.GetAttribute("title"));
        Assert.Equal("lazy", frame.GetAttribute("loading"));
        Assert.Contains(doc.QuerySelectorAll("a"), a => a.GetAttribute("href") == "https://www.openstreetmap.org/copyright");
    }

    [Fact]
    public async Task A_listing_with_a_withheld_address_shows_no_address_slug_map_or_coordinates()
    {
        var (status, doc) = await Fetch("/listing/FX-WITHHELD/999-secret-ln-houma-la-70360");
        Assert.Equal(HttpStatusCode.OK, status);
        var html = doc.DocumentElement.OuterHtml;
        Assert.Equal("Address withheld", doc.QuerySelector("h1")!.TextContent);
        Assert.Equal("Houma, LA 70360", doc.QuerySelector(".listing__city")!.TextContent);
        Assert.DoesNotContain("Secret", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("999", html);
        Assert.DoesNotContain("openstreetmap", html);
        Assert.DoesNotContain("29.6", html);
        Assert.DoesNotContain("View on map", html);
        Assert.Empty(doc.QuerySelectorAll("iframe"));
        Assert.Contains("withheld at the seller's request", doc.Body!.TextContent);
        Assert.Equal("https://search.test/listing/FX-WITHHELD", doc.QuerySelector("link[rel=canonical]")!.GetAttribute("href"));
        Assert.StartsWith("Address withheld, Houma", doc.QuerySelector("title")!.TextContent);
    }

    [Theory]
    [InlineData("OTHER-1", "another tenant's source")]
    [InlineData("FX-REMOVED", "removed from the feed")]
    [InlineData("FX-NOWEB", "the seller opted out of internet display")]
    [InlineData("FX-SOLD", "closed, which the source may not display")]
    [InlineData("NO-SUCH-LISTING", "unknown")]
    public async Task A_listing_the_tenant_may_not_show_is_the_branded_404_with_a_link_to_search(string id, string why)
    {
        var (status, doc) = await Fetch("/listing/" + id + "/anything");
        var expected = id is "NO-SUCH-LISTING" or "OTHER-1" ? HttpStatusCode.NotFound : HttpStatusCode.Gone;   // a listing the tenant once had answers 410 (L16 4.6)
        Assert.True(status == expected, why + " got " + status);
        Assert.Contains(expected == HttpStatusCode.Gone ? "no longer available" : "not found", doc.QuerySelector("h1")!.TextContent, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("/", doc.QuerySelector("main a.button")!.GetAttribute("href"));
        Assert.Equal("Search homes", doc.QuerySelector("main a.button")!.TextContent);
        Assert.NotNull(doc.QuerySelector(".site-header"));
        Assert.NotNull(doc.QuerySelector(".site-footer"));
        Assert.Single(doc.QuerySelectorAll("meta[name=robots]"));
        Assert.DoesNotContain("Oak St", doc.Body!.TextContent);
    }

    [Fact]
    public async Task A_pending_listing_may_be_shown_because_the_source_allows_pending()
    {
        var (status, doc) = await Fetch("/listing/FX-PENDING");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Pending", doc.QuerySelector(".listing__price .badge")!.TextContent);
    }

    [Fact]
    public async Task The_other_tenant_reaches_its_own_listing_and_not_the_first_tenants()
    {
        var other = _factory.ClientFor(SearchFixture.OtherHost);
        Assert.Equal(HttpStatusCode.OK, (await Fetch("/listing/OTHER-1", other)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Fetch("/listing/FX-007", other)).Status);
    }

    [Fact]
    public async Task Open_graph_tags_describe_the_listing_with_an_absolute_image_and_the_canonical_url()
    {
        var (_, doc) = await Fetch("/listing/FX-007/x");
        string Og(string name) => doc.QuerySelector($"meta[property='og:{name}']")!.GetAttribute("content")!;
        Assert.Equal("106 Oak St, Houma · $106,000", Og("title"));
        Assert.Equal("Searcher Realty", Og("site_name"));
        Assert.Equal("https://search.test/listing/FX-007", Og("url"));
        Assert.Equal("https://photos.example.test/FX-007-a.jpg", Og("image"));
        Assert.StartsWith("A bright three bedroom home near the bayou.", Og("description"));
        Assert.True(Og("description").Length <= 201);
    }

    // ---- The MLS-number shortcut ----

    [Theory]
    [InlineData("q=FX-007", "/listing/FX-007/106-oak-st-houma-la-70360")]
    [InlineData("q=fx-007", "/listing/FX-007/106-oak-st-houma-la-70360")]
    [InlineData("q=%20FX-007%20&city=Thibodaux", "/listing/FX-007/106-oak-st-houma-la-70360")]
    [InlineData("q=FX-WITHHELD", "/listing/FX-WITHHELD")]
    [InlineData("q=FX-PENDING", "/listing/FX-PENDING/55-pending-pl-houma-la-70360")]
    public async Task An_exact_mls_number_in_the_search_box_lands_on_the_detail_page(string query, string location)
    {
        var response = await _client.GetAsync("/search?" + query);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(location, response.Headers.Location!.IsAbsoluteUri ? response.Headers.Location.PathAndQuery : response.Headers.Location.OriginalString);
    }

    [Theory]
    [InlineData("q=FX-00")]
    [InlineData("q=OTHER-1")]
    [InlineData("q=FX-REMOVED")]
    [InlineData("q=FX-NOWEB")]
    [InlineData("q=FX-SOLD")]
    [InlineData("q=106%20Oak")]
    public async Task Anything_else_in_the_search_box_is_an_ordinary_search(string query)
    {
        var response = await _client.GetAsync("/search?" + query);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task The_shortcut_works_from_the_home_page_form_and_keeps_the_account_key()
    {
        var home = await Fetch("/");
        var form = home.Doc.QuerySelector("form.filter-bar")!;
        Assert.Equal("q", form.QuerySelector("input[type=search]")!.GetAttribute("name"));
        var platform = _factory.ClientFor("localhost");
        var response = await platform.GetAsync("/search?account=searcher&q=FX-007");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/listing/FX-007/106-oak-st-houma-la-70360?account=searcher", response.Headers.Location!.PathAndQuery);
    }

    // ---- Back to results ----

    [Fact]
    public async Task Back_to_results_returns_to_the_visitors_own_search_when_they_came_from_one()
    {
        var own = await Fetch("/listing/FX-007", referer: "http://search.test/search?sort=price-asc&city=Houma&maxPrice=150000&page=2&foo=bar");
        Assert.Equal("/search?city=Houma&maxPrice=150000&sort=price-asc&page=2", own.Doc.QuerySelector(".listing__back a")!.GetAttribute("href"));
        Assert.Equal("← Back to results", own.Doc.QuerySelector(".listing__back a")!.TextContent);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("https://evil.example.test/search?city=Houma")]
    [InlineData("http://search.test/somewhere-else?city=Houma")]
    [InlineData("http://search.test.evil.test/search?q=x")]
    public async Task Back_to_results_falls_back_to_the_default_search_for_any_other_referrer(string? referer)
    {
        var (_, doc) = await Fetch("/listing/FX-007", referer: referer);
        Assert.Equal("/search", doc.QuerySelector(".listing__back a")!.GetAttribute("href"));
    }

    [Fact]
    public async Task A_card_on_the_results_page_leads_to_a_working_detail_page()
    {
        var (_, results) = await Fetch("/search?q=106%20Oak");
        var href = results.QuerySelector(".listing-card__link")!.GetAttribute("href")!;
        var (status, doc) = await Fetch(href);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("106 Oak St", doc.QuerySelector("h1")!.TextContent);
    }

    [Fact]
    public async Task On_a_platform_host_detail_links_carry_the_account_key()
    {
        var (_, doc) = await Fetch("/listing/FX-007?account=searcher", _factory.ClientFor("localhost"));
        Assert.Equal("/search?account=searcher", doc.QuerySelector(".listing__back a")!.GetAttribute("href"));
    }

    [Fact]
    public async Task The_detail_page_has_no_inline_script_or_style()
    {
        var response = await _client.GetAsync("/listing/FX-007");
        var html = await response.Content.ReadAsStringAsync();
        var doc = Parse(html);
        Assert.All(doc.QuerySelectorAll("script"), s => Assert.True(s.GetAttribute("src") is not null || s.GetAttribute("type") == "application/ld+json"));
        Assert.Empty(doc.QuerySelectorAll("style, [style], [onclick], [onload]"));
    }
}
