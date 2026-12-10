using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using ListingSearch.Contract;
using ListingSearch.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace ListingSearch.Tests;

/// <summary>The factory plus the known listings of <see cref="SearchFixture"/>, created once per test class.</summary>
public sealed class SearchDataFactory : SearchFactory, IAsyncLifetime
{
    public SearchFixture Data { get; private set; } = null!;
    public async Task InitializeAsync() => Data = await SearchFixture.CreateAsync(this);
    Task IAsyncLifetime.DisposeAsync() => Task.CompletedTask;
}

public class SearchTests : IClassFixture<SearchDataFactory>
{
    private readonly SearchFactory _factory;
    private readonly SearchFixture _data;
    private readonly HttpClient _client;

    public SearchTests(SearchDataFactory factory)
    {
        _factory = factory;
        _data = factory.Data;
        _client = factory.ClientFor(SearchFixture.Host);
    }
    private async Task<IHtmlDocument> Get(string url, HttpClient? client = null)
    {
        var response = await (client ?? _client).GetAsync(url);
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        return new HtmlParser().ParseDocument(await response.Content.ReadAsStringAsync());
    }

    private static List<string> Ids(IDocument doc) =>
        doc.QuerySelectorAll(".listing-card__link").Select(a => a.GetAttribute("href")!.Split('?')[0].Split('/')[2]).ToList();

    private async Task<List<string>> IdsFor(string url) => Ids(await Get(url));

    // ---- Filters ----

    [Fact]
    public async Task With_no_filter_the_visitor_sees_the_tenants_displayable_listings_only()
    {
        var doc = await Get("/search");
        Assert.Equal($"{_data.DefaultVisible.Count()} homes", doc.QuerySelector(".results-count")!.TextContent);
        var all = new List<string>();
        for (var page = 1; page <= 3; page++) all.AddRange(await IdsFor("/search?page=" + page));
        Assert.Equal(_data.DefaultVisible.Select(r => r.ListingId).Order(), all.Order());
        foreach (var hidden in new[] { "FX-PENDING", "FX-SOLD", "FX-REMOVED", "FX-NOWEB", "OTHER-1" }) Assert.DoesNotContain(hidden, all);
    }

    [Theory]
    [InlineData("q=Thibodaux", "FX-CONDO")]
    [InlineData("q=70301", "FX-CONDO")]
    [InlineData("q=7%20River", "FX-CONDO")]
        [InlineData("zip=70363", "FX-LAND")]
    [InlineData("city=thibodaux", "FX-CONDO")]
    [InlineData("type=land", "FX-LAND")]
    [InlineData("type=condo,land&sort=price-desc", "FX-CONDO,FX-LAND")]
    [InlineData("maxPrice=100000", "FX-001,FX-LAND")]
    [InlineData("minPrice=175000&maxPrice=175000", "FX-WITHHELD")]
    [InlineData("beds=4", "FX-WITHHELD")]
    [InlineData("baths=3", "FX-WITHHELD")]
    [InlineData("status=pending", "FX-PENDING")]
    [InlineData("q=Secret", "")]
    [InlineData("q=999%20Secret", "")]
    [InlineData("status=sold", "")]
    [InlineData("status=active,sold&q=Thibodaux", "FX-CONDO")]
    [InlineData("city=Nowhere", "")]
    public async Task Each_core_filter_selects_the_right_rows(string query, string expected)
    {
        var ids = (await IdsFor("/search?" + query)).Order().ToList();
        Assert.Equal(expected.Split(',', StringSplitOptions.RemoveEmptyEntries).Order().ToList(), ids);
    }

    [Fact]
    public async Task Several_filters_combine_and_a_city_list_matches_either_city()
    {
        Assert.Equal(["FX-CONDO"], await IdsFor("/search?city=Houma,Thibodaux&beds=2&type=condo&maxPrice=160000"));
        var both = await IdsFor("/search?city=Thibodaux,Houma&type=condo,land");
        Assert.Equal(["FX-CONDO", "FX-LAND"], both.Order().ToList());
    }

    [Fact]
    public async Task A_withheld_address_never_matches_a_street_search_and_shows_no_address_or_slug()
    {
        Assert.Empty(await IdsFor("/search?q=999"));
        var doc = await Get("/search?minPrice=175000&maxPrice=175000");
        var card = doc.QuerySelector(".listing-card")!;
        Assert.Contains("Address withheld", card.TextContent);
        Assert.DoesNotContain("Secret", doc.Body!.InnerHtml);
        Assert.Equal("/listing/FX-WITHHELD", card.QuerySelector("a")!.GetAttribute("href"));
    }

    [Fact]
    public async Task A_partial_mls_number_in_q_is_an_ordinary_text_search_with_no_match()
    {
        Assert.Empty(await IdsFor("/search?q=FX-00"));
    }

    // ---- Sorts ----

    public static TheoryData<string> Sorts => new() { "newest", "price-asc", "price-desc", "sqft-desc", "beds-desc", "updated", "lot-desc", "year-desc" };

    [Theory]
    [MemberData(nameof(Sorts))]
    public async Task Each_sort_orders_the_page_as_documented(string sort)
    {
        var visible = _data.DefaultVisible.Select((r, i) => (Row: r, Index: i)).ToList();
        IOrderedEnumerable<(Listing Row, int Index)> ordered = sort switch
        {
            "price-asc" => visible.OrderBy(x => x.Row.ListPrice),
            "price-desc" => visible.OrderByDescending(x => x.Row.ListPrice),
            "sqft-desc" => visible.OrderByDescending(x => x.Row.LivingArea),
            "beds-desc" => visible.OrderByDescending(x => x.Row.BedroomsTotal),
            "updated" => visible.OrderByDescending(x => x.Row.ModificationTimestamp),
            "lot-desc" => visible.OrderByDescending(x => x.Row.LotSizeAcres),
            "year-desc" => visible.OrderByDescending(x => x.Row.YearBuilt),
            _ => visible.OrderByDescending(x => x.Row.OnMarketDate)
        };
        var expected = ordered.ThenBy(x => x.Index).Select(x => x.Row.ListingId).Take(24).ToList();
        Assert.Equal(expected, await IdsFor("/search?sort=" + sort));
    }

    // ---- Paging ----

    [Fact]
    public async Task Pages_hold_24_each_cover_every_row_once_and_the_pager_links_them()
    {
        var total = _data.DefaultVisible.Count();
        var seen = new List<string>();
        var pages = (total + 23) / 24;
        for (var page = 1; page <= pages; page++)
        {
            var doc = await Get($"/search?sort=price-asc&page={page}");
            var ids = Ids(doc);
            Assert.Equal(page < pages ? 24 : total - 24 * (pages - 1), ids.Count);
            seen.AddRange(ids);
            Assert.Equal(page > 1, doc.QuerySelector("link[rel=prev]") is not null);
            Assert.Equal(page < pages, doc.QuerySelector("link[rel=next]") is not null);
            Assert.Equal(page > 1, doc.QuerySelector("a[rel=prev]") is not null);
            Assert.Equal(page < pages, doc.QuerySelector("a[rel=next]") is not null);
            Assert.Equal(page.ToString(), doc.QuerySelector(".pager__link--current")!.TextContent.Replace("Page", "").Trim());
        }
        Assert.Equal(total, seen.Distinct().Count());
        Assert.Equal(total, seen.Count);
    }

    [Fact]
    public async Task Pager_links_keep_the_filters_and_use_the_canonical_form()
    {
        var doc = await Get("/search?sort=price-asc&maxPrice=190000&page=1&unknown=1");
        var next = doc.QuerySelector("a[rel=next]")!.GetAttribute("href");
        Assert.Equal("/search?maxPrice=190000&sort=price-asc&page=2", next);
    }

    [Fact]
    public async Task A_page_beyond_the_end_shows_the_last_page_and_a_junk_page_shows_the_first()
    {
        var last = await IdsFor("/search?page=99");
        Assert.Equal(await IdsFor("/search?page=3"), last);
        Assert.Equal(await IdsFor("/search"), await IdsFor("/search?page=banana"));
        var doc = await Get("/search?page=99");
        Assert.EndsWith("/search?page=3", doc.QuerySelector("link[rel=canonical]")!.GetAttribute("href"));
    }

    [Fact]
    public async Task An_empty_result_offers_a_way_out()
    {
        var doc = await Get("/search?city=Houma&minPrice=900000&sort=price-desc");
        Assert.Empty(doc.QuerySelectorAll(".listing-card"));
        Assert.Equal("No homes", doc.QuerySelector(".results-count")!.TextContent);
        Assert.Contains("No homes match your search", doc.Body!.TextContent);
        Assert.Equal("/search?sort=price-desc", doc.QuerySelector(".empty-results a.button")!.GetAttribute("href"));
        var cityLinks = doc.QuerySelectorAll(".empty-results .city-links__link").Select(a => a.GetAttribute("href")).ToList();
        Assert.Contains("/search?city=Houma", cityLinks);
        Assert.Contains("/search?city=Thibodaux", cityLinks);
    }

    // ---- URLs ----

    [Fact]
    public async Task The_canonical_link_is_the_canonical_serialization_on_the_tenants_origin()
    {
        var doc = await Get("/search?sort=price-asc&view=list&city=Houma&maxPrice=200000&page=1&foo=bar&beds=3");
        Assert.Equal("https://search.test/search?city=Houma&maxPrice=200000&beds=3&sort=price-asc", doc.QuerySelector("link[rel=canonical]")!.GetAttribute("href"));
        Assert.Equal("https://search.test/search", (await Get("/search")).QuerySelector("link[rel=canonical]")!.GetAttribute("href"));
        Assert.Equal("https://search.test/", (await Get("/")).QuerySelector("link[rel=canonical]")!.GetAttribute("href"));
        Assert.Single((await Get("/search?city=Houma")).QuerySelectorAll("link[rel=canonical]"));
    }

    [Fact]
    public async Task Submitting_the_filter_form_gives_a_url_that_reproduces_the_same_results_when_opened_fresh()
    {
        var doc = await Get("/search?city=Houma&maxPrice=150000&sort=price-desc&zip=70360&view=grid");
        var form = doc.QuerySelector("form.filter-bar") as IHtmlFormElement;
        Assert.NotNull(form);
        Assert.Equal("get", form!.Method);
        Assert.Equal("/search", form.GetAttribute("action"));
        // Change a filter the way a visitor would, then submit as a browser does (all fields, empty ones included).
        form.QuerySelector<IHtmlSelectElement>("#filter-beds")!.Value = "3";
        form.QuerySelector<IHtmlInputElement>("#filter-min-price")!.Value = "120000";
        var href = "/search?" + await new FormUrlEncodedContent(ReadFields(form)).ReadAsStringAsync();
        var fromForm = await Get(href);
        var canonicalPath = new Uri(fromForm.QuerySelector("link[rel=canonical]")!.GetAttribute("href")!).PathAndQuery;
        // The canonical form drops only the layout choice (L16 4.3).
        Assert.Equal("/search?city=Houma&zip=70360&minPrice=120000&maxPrice=150000&beds=3&sort=price-desc", canonicalPath);
        var fresh = await IdsFor(canonicalPath);
        Assert.Equal(Ids(fromForm), fresh);
        Assert.NotEmpty(fresh);
        Assert.All(fresh, id => Assert.Contains(id, _data.Rows.Where(r => r.ListPrice is >= 120000 and <= 150000).Select(r => r.ListingId)));
    }

    private static IEnumerable<KeyValuePair<string, string>> ReadFields(IHtmlFormElement form)
    {
        foreach (var el in form.Elements.OfType<IHtmlInputElement>().Where(i => i.Name is not null && i.Type is not "submit")) yield return new(el.Name!, el.Value ?? "");
        foreach (var el in form.Elements.OfType<IHtmlSelectElement>().Where(s => s.Name is not null)) yield return new(el.Name!, el.Value ?? "");
    }

    [Fact]
    public async Task Filters_the_bar_has_no_control_for_survive_the_form_and_show_as_removable_chips()
    {
        var doc = await Get("/search?zip=70360&features=waterfront&status=active,pending&city=Houma,Thibodaux");
        var hidden = doc.QuerySelectorAll("form.filter-bar input[type=hidden]").ToDictionary(i => i.GetAttribute("name")!, i => i.GetAttribute("value")!);
        Assert.Equal("70360", hidden["zip"]);
        Assert.Equal("waterfront", hidden["features"]);
        Assert.Equal("active,pending", hidden["status"]);
        Assert.Equal("Houma,Thibodaux", hidden["city"]);
        Assert.Null(doc.QuerySelector("#filter-city"));
        var chips = doc.QuerySelectorAll(".chip").ToList();
        Assert.Equal(4, chips.Count);
        Assert.Contains(chips, c => c.TextContent.Contains("ZIP: 70360"));
        var removeZip = chips.Single(c => c.TextContent.Contains("ZIP")).QuerySelector("a")!.GetAttribute("href");
        Assert.Equal("/search?city=Houma,Thibodaux&status=active,pending&features=waterfront", removeZip);
    }

    // ---- Cards and layout ----

    [Fact]
    public async Task A_card_shows_photo_price_address_facts_and_status_in_that_order()
    {
        var doc = await Get("/search?q=106%20Oak");
        var card = doc.QuerySelector(".listing-card")!;
        var order = card.QuerySelectorAll("img, .listing-card__price, .listing-card__address, .listing-card__facts, .listing-card__status").Select(e => e.LocalName == "img" ? "photo" : e.ClassList.First(c => c.StartsWith("listing-card__")).Replace("listing-card__", "")).ToList();
        Assert.Equal(["photo", "price", "address", "facts", "status"], order);
        Assert.Equal("$106,000", card.QuerySelector(".listing-card__price")!.TextContent);
        Assert.Equal("106 Oak St", card.QuerySelector(".listing-card__link")!.TextContent);
        Assert.Equal("Houma, LA 70360", card.QuerySelector(".listing-card__city")!.TextContent);
        Assert.Equal(["3 bd", "2 ba", "1,560 sq ft"], card.QuerySelectorAll(".listing-card__facts li").Select(li => li.TextContent).ToList());
        Assert.Equal("Active", card.QuerySelector(".listing-card__status")!.TextContent);
        Assert.Equal("/listing/FX-007/106-oak-st-houma-la-70360", card.QuerySelector(".listing-card__link")!.GetAttribute("href"));
        var img = card.QuerySelector("img")!;
        Assert.Equal("Photo of 106 Oak St", img.GetAttribute("alt"));
        Assert.Equal(("800", "600"), (img.GetAttribute("width"), img.GetAttribute("height")));
    }

    [Fact]
    public async Task List_and_grid_views_use_their_own_layout_class_and_the_toggle_marks_the_current_one()
    {
        var list = await Get("/search");
        Assert.NotNull(list.QuerySelector("ul.results.results--list"));
        Assert.Equal("List", list.QuerySelector(".view-toggle__link[aria-current]")!.TextContent);
        var grid = await Get("/search?view=grid");
        Assert.NotNull(grid.QuerySelector("ul.results.results--grid"));
        Assert.Equal("Grid", grid.QuerySelector(".view-toggle__link[aria-current]")!.TextContent);
        Assert.Contains("view=grid", grid.QuerySelector("a[rel=next]")!.GetAttribute("href"));
    }

    [Fact]
    public async Task Results_work_without_javascript_there_is_no_script_and_every_control_is_a_form_field_or_link()
    {
        var html = await (await _client.GetAsync("/search?page=2")).Content.ReadAsStringAsync();
        var doc = new HtmlParser().ParseDocument(html);
        Assert.Empty(doc.QuerySelectorAll("script"));
        Assert.Empty(doc.QuerySelectorAll("[onclick],[onchange],[onsubmit]"));
        Assert.All(doc.QuerySelectorAll("select, input:not([type=hidden])"), e => Assert.NotNull(doc.QuerySelector($"label[for='{e.Id}']")));
        Assert.NotNull(doc.QuerySelector("form.filter-bar button[type=submit]"));
    }

    // ---- Home ----

    [Fact]
    public async Task The_home_page_has_the_heading_the_search_form_and_a_link_per_city()
    {
        var doc = await Get("/");
        Assert.Equal("Search homes for sale", doc.QuerySelector("h1")!.TextContent);
        var form = doc.QuerySelector("form.filter-bar")!;
        Assert.Equal("get", form.GetAttribute("method"));
        Assert.NotNull(form.QuerySelector("input[name=q]"));
        var links = doc.QuerySelectorAll(".city-links__link").ToDictionary(a => a.GetAttribute("href")!, a => a.TextContent.Trim());
        Assert.Equal(["/search?city=Houma", "/search?city=Thibodaux"], links.Keys.Order().ToList());
        Assert.Equal($"Houma ({_data.DefaultVisible.Count(r => r.City == "Houma")})", links["/search?city=Houma"]);
    }

    // ---- Isolation ----

    [Fact]
    public async Task A_tenant_sees_only_the_sources_it_subscribes_to()
    {
        var other = _factory.ClientFor(SearchFixture.OtherHost);
        Assert.Equal(["OTHER-1"], await IdsFor("/search", other));
        Assert.Equal("1 home", (await Get("/search", other)).QuerySelector(".results-count")!.TextContent);
        Assert.DoesNotContain("OTHER-1", await IdsFor("/search?q=OTHER-1"));
        Assert.Equal(["/search?city=Elsewhere"], (await Get("/", other)).QuerySelectorAll(".city-links__link").Select(a => a.GetAttribute("href")).ToList());
    }

    private async Task<List<string>> IdsFor(string url, HttpClient client) => Ids(await Get(url, client));

    [Fact]
    public async Task On_a_platform_host_the_account_key_travels_in_links_and_the_form()
    {
        var doc = await Get("/search?account=searcher&maxPrice=110000", _factory.ClientFor("localhost"));
        Assert.Equal("searcher", doc.QuerySelector("form.filter-bar input[name=account]")!.GetAttribute("value"));
        Assert.All(doc.QuerySelectorAll(".listing-card__link"), a => Assert.EndsWith("account=searcher", a.GetAttribute("href")));
        Assert.Contains("account=searcher", doc.QuerySelector(".view-toggle__link")!.GetAttribute("href"));
        Assert.Equal("/search", doc.QuerySelector("form.filter-bar")!.GetAttribute("action"));
    }
}
