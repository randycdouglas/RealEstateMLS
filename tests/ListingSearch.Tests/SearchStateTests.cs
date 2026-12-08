using AngleSharp.Html.Parser;
using ListingSearch.Web.Data;

namespace ListingSearch.Tests;

/// <summary>The sample banner, the robots meta, the "being set up" state and the result cap.</summary>
public sealed class SampleDataFactory : SearchFactory, IAsyncLifetime
{
    public SearchFixture Data { get; private set; } = null!;
    public async Task InitializeAsync() => Data = await SearchFixture.CreateAsync(this, sampleSource: true, maxResults: 30);
    Task IAsyncLifetime.DisposeAsync() => Task.CompletedTask;
}

public class SearchStateTests : IClassFixture<SampleDataFactory>
{
    private readonly SampleDataFactory _factory;
    public SearchStateTests(SampleDataFactory factory) => _factory = factory;

    private async Task<AngleSharp.Html.Dom.IHtmlDocument> Get(string host, string url, int status = 200)
    {
        var response = await _factory.ClientFor(host).GetAsync(url);
        Assert.Equal(status, (int)response.StatusCode);
        return new HtmlParser().ParseDocument(await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/search")]
    [InlineData("/search?city=Houma&page=2")]
    [InlineData("/search?city=Nowhere")]
    public async Task A_tenant_with_a_sample_source_shows_the_banner_and_exactly_one_robots_meta_on_every_page(string url)
    {
        var doc = await Get(SearchFixture.Host, url);
        Assert.Equal("Sample data. These are not real listings.", doc.QuerySelector(".sample-banner")!.TextContent.Trim());
        Assert.Single(doc.QuerySelectorAll(".sample-banner"));
        var robots = doc.QuerySelectorAll("meta[name=robots]").ToList();
        Assert.Single(robots);
        Assert.Equal("noindex, nofollow", robots[0].GetAttribute("content"));
    }

    [Fact]
    public async Task A_listing_detail_page_carries_the_banner_and_one_robots_meta_and_so_does_its_404()
    {
        var detail = await Get(SearchFixture.Host, "/listing/FX-001");
        Assert.Single(detail.QuerySelectorAll(".sample-banner"));
        Assert.Single(detail.QuerySelectorAll("meta[name=robots]"));
        var missing = await Get(SearchFixture.Host, "/listing/NO-SUCH", 404);
        Assert.Single(missing.QuerySelectorAll(".sample-banner"));
        Assert.Single(missing.QuerySelectorAll("meta[name=robots]"));
    }

    [Fact]
    public async Task The_branded_not_found_page_carries_the_banner_and_one_robots_meta_too()
    {
        var doc = await Get(SearchFixture.Host, "/no-such-page", 404);
        Assert.Single(doc.QuerySelectorAll(".sample-banner"));
        Assert.Single(doc.QuerySelectorAll("meta[name=robots]"));
    }

    [Fact]
    public async Task A_tenant_without_a_sample_source_has_no_banner_but_is_still_not_indexable()
    {
        foreach (var url in new[] { "/", "/search" })
        {
            var doc = await Get(SearchFixture.OtherHost, url);
            Assert.Empty(doc.QuerySelectorAll(".sample-banner"));
            Assert.Equal("noindex, nofollow", Assert.Single(doc.QuerySelectorAll("meta[name=robots]")).GetAttribute("content"));
        }
    }

    [Fact]
    public async Task The_platform_page_is_not_indexable_either()
    {
        var response = await _factory.ClientFor("localhost", SearchFactory.Deployed(platformHost: "localhost")).GetAsync("/");
        var doc = new HtmlParser().ParseDocument(await response.Content.ReadAsStringAsync());
        Assert.Contains("platform address", doc.Body!.TextContent);
        Assert.Single(doc.QuerySelectorAll("meta[name=robots]"));
        Assert.Empty(doc.QuerySelectorAll(".sample-banner"));
    }

    [Fact]
    public async Task A_tenant_with_no_sources_or_no_finished_sync_is_being_set_up()
    {
        await _factory.AddTenantAsync("nosources", "No Sources Realty", TenantStatus.Active, "nosources.test");
        var tenantId = await _factory.AddTenantAsync("unsynced", "Unsynced Realty", TenantStatus.Active, "unsynced.test");
        await _factory.WithDbAsync(async db =>
        {
            var source = new ListingSource { Code = "unsynced", Name = "Unsynced", ProviderKind = ListingProviderKind.Sample, MediaMode = MediaMode.RemoteUrl };
            db.ListingSources.Add(source);
            await db.SaveChangesAsync();
            db.TenantSources.Add(new TenantSource { TenantId = tenantId, SourceId = source.Id });
            await db.SaveChangesAsync();
            return 0;
        });
        foreach (var host in new[] { "nosources.test", "unsynced.test" })
            foreach (var url in new[] { "/", "/search", "/search?city=Houma&page=4" })
            {
                var doc = await Get(host, url);
                Assert.Equal("Listings are being set up.", doc.QuerySelector(".setting-up")!.TextContent);
                Assert.Empty(doc.QuerySelectorAll(".listing-card, form.filter-bar"));
                Assert.Single(doc.QuerySelectorAll("meta[name=robots]"));
            }
    }

    [Fact]
    public async Task Results_stop_at_the_sources_cap_and_ask_the_visitor_to_refine()
    {
        var total = _factory.Data.DefaultVisible.Count();
        var first = await Get(SearchFixture.Host, "/search");
        Assert.Equal($"{total} homes", first.QuerySelector(".results-count")!.TextContent);
        Assert.Contains($"Only the first 30 of {total} matches can be shown. Refine your search", first.QuerySelector(".results-cap")!.TextContent);
        Assert.Equal(24, first.QuerySelectorAll(".listing-card").Length);
        var second = await Get(SearchFixture.Host, "/search?page=2");
        Assert.Equal(6, second.QuerySelectorAll(".listing-card").Length);
        Assert.Null(second.QuerySelector("a[rel=next]"));
        var beyond = await Get(SearchFixture.Host, "/search?page=3");
        Assert.Equal(6, beyond.QuerySelectorAll(".listing-card").Length);
    }

    [Fact]
    public async Task A_narrow_search_under_the_cap_shows_no_cap_message()
    {
        var doc = await Get(SearchFixture.Host, "/search?city=Thibodaux");
        Assert.Empty(doc.QuerySelectorAll(".results-cap"));
    }
}
