using System.Net;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using ListingSearch.Web.Data;

namespace ListingSearch.Tests;

public class TenancyTests(SearchFactory factory) : IClassFixture<SearchFactory>
{
    private static IDocument Parse(string html) => new HtmlParser().ParseDocument(html);

    private static async Task AssertPlain404(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.StartsWith("text/plain", response.Content.Headers.ContentType?.MediaType + "");
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal("Not found", body);
        Assert.DoesNotContain("<html", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_domain_row_resolves_its_tenant_and_ignores_account()
    {
        await factory.AddTenantAsync("acme", "Acme Realty", TenantStatus.Active, "acme.test");
        var client = factory.ClientFor("acme.test", SearchFactory.Deployed());
        var doc = Parse(await client.GetStringAsync("/?account=demo"));
        Assert.Equal("Search homes for sale · Acme Realty", doc.QuerySelector("title")?.TextContent);
        Assert.Equal("Acme Realty", doc.QuerySelector(".site-header .brand")?.TextContent);
    }

    [Fact]
    public async Task Two_domains_both_serve_and_both_point_canonical_at_the_primary()
    {
        await factory.AddTenantAsync("twohosts", "Two Hosts Realty", TenantStatus.Active, "primary.twohosts.test", "second.twohosts.test");
        foreach (var host in new[] { "primary.twohosts.test", "second.twohosts.test" })
        {
            var client = factory.ClientFor(host, SearchFactory.Deployed());
            var response = await client.GetAsync("/");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var doc = Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("https://primary.twohosts.test/", doc.QuerySelector("link[rel=canonical]")?.GetAttribute("href"));
        }
    }

    [Fact]
    public async Task A_platform_host_with_a_key_resolves_that_tenant_and_links_carry_the_key()
    {
        await factory.AddTenantAsync("viaquery", "Via Query Realty");
        var client = factory.ClientFor("platform.test", SearchFactory.Deployed("platform.test"));
        var response = await client.GetAsync("/?account=viaquery");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var doc = Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("Search homes for sale · Via Query Realty", doc.QuerySelector("title")?.TextContent);
        var links = doc.QuerySelectorAll("a[href^='/']").Select(a => a.GetAttribute("href")).ToList();
        Assert.NotEmpty(links);
        Assert.All(links, href => Assert.Contains("account=viaquery", href));
        Assert.Contains("account=viaquery", doc.QuerySelector("link[rel=canonical]")!.GetAttribute("href"));
    }

    [Fact]
    public async Task A_domain_resolved_page_has_no_account_in_any_internal_link()
    {
        await factory.AddTenantAsync("nokey", "No Key Realty", TenantStatus.Active, "nokey.test");
        var client = factory.ClientFor("nokey.test", SearchFactory.Deployed());
        var doc = Parse(await client.GetStringAsync("/"));
        var links = doc.QuerySelectorAll("a[href^='/']").Select(a => a.GetAttribute("href")).ToList();
        Assert.NotEmpty(links);
        Assert.All(links, href => Assert.DoesNotContain("account", href));
    }

    [Fact]
    public async Task A_platform_host_without_a_key_serves_the_platform_page_and_404s_elsewhere()
    {
        var client = factory.ClientFor("platform.test", SearchFactory.Deployed("platform.test"));
        var response = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var doc = Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("Listing search", doc.QuerySelector("h1")?.TextContent);
        Assert.Null(doc.QuerySelector(".site-header"));
        await AssertPlain404(await client.GetAsync("/search"));
        await AssertPlain404(await client.GetAsync("/?account=no-such-tenant"));
    }

    [Fact]
    public async Task A_domain_row_naming_a_platform_host_is_ignored()
    {
        await factory.AddTenantAsync("claimant", "Claimant Realty", TenantStatus.Active, "claimed.test");
        var settings = SearchFactory.Deployed("claimed.test");
        var client = factory.ClientFor("claimed.test", settings);
        var doc = Parse(await client.GetStringAsync("/"));
        Assert.Equal("Listing search", doc.QuerySelector("h1")?.TextContent);
    }

    [Fact]
    public async Task An_unknown_host_gets_the_plain_404()
    {
        var client = factory.ClientFor("nobody.test", SearchFactory.Deployed());
        await AssertPlain404(await client.GetAsync("/"));
        await AssertPlain404(await client.GetAsync("/search?account=beautifulday"));
    }

    [Fact]
    public async Task A_resolved_tenant_with_an_unknown_path_gets_the_branded_404_with_a_link_home()
    {
        await factory.AddTenantAsync("brand404", "Brand 404 Realty", TenantStatus.Active, "brand404.test");
        var client = factory.ClientFor("brand404.test", SearchFactory.Deployed());
        var response = await client.GetAsync("/no-such-page");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.StartsWith("text/html", response.Content.Headers.ContentType?.MediaType + "");
        var doc = Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("Brand 404 Realty", doc.QuerySelector(".site-header .brand")?.TextContent);
        Assert.Equal("/", doc.QuerySelector("main a.button")?.GetAttribute("href"));
    }

    [Fact]
    public async Task Admin_and_account_paths_are_404_on_a_host_that_is_not_an_admin_host()
    {
        await factory.AddTenantAsync("noadmin", "No Admin Realty", TenantStatus.Active, "noadmin.test");
        var client = factory.ClientFor("noadmin.test", SearchFactory.Deployed(adminHost: "admin.test"));
        await AssertPlain404(await client.GetAsync("/admin"));
        await AssertPlain404(await client.GetAsync("/admin/tenants"));
        await AssertPlain404(await client.GetAsync("/account/login"));
    }

    [Fact]
    public async Task An_admin_only_host_serves_nothing_public_but_healthz()
    {
        var client = factory.ClientFor("admin.test", SearchFactory.Deployed(adminHost: "admin.test"));
        await AssertPlain404(await client.GetAsync("/"));
        await AssertPlain404(await client.GetAsync("/search"));
        await AssertPlain404(await client.GetAsync("/admin"));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/healthz")).StatusCode);
    }

    [Fact]
    public async Task A_host_that_is_both_admin_and_tenant_serves_the_tenant_site_at_root()
    {
        await factory.AddTenantAsync("pathmode", "Path Mode Realty", TenantStatus.Active, "pathmode.test");
        var client = factory.ClientFor("pathmode.test", SearchFactory.Deployed(adminHost: "pathmode.test"));
        var response = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Search homes for sale · Path Mode Realty", Parse(await response.Content.ReadAsStringAsync()).QuerySelector("title")?.TextContent);
    }

    [Fact]
    public async Task A_draft_tenant_is_404_and_a_closed_tenant_is_404()
    {
        await factory.AddTenantAsync("drafty", "Drafty Realty", TenantStatus.Draft, "drafty.test");
        await factory.AddTenantAsync("closedy", "Closedy Realty", TenantStatus.Closed, "closedy.test");
        await AssertPlain404(await factory.ClientFor("drafty.test", SearchFactory.Deployed()).GetAsync("/"));
        await AssertPlain404(await factory.ClientFor("closedy.test", SearchFactory.Deployed()).GetAsync("/"));
        var platform = factory.ClientFor("platform.test", SearchFactory.Deployed("platform.test"));
        await AssertPlain404(await platform.GetAsync("/?account=drafty"));
        await AssertPlain404(await platform.GetAsync("/?account=closedy"));
    }

    [Fact]
    public async Task A_suspended_tenant_is_503_with_retry_after_and_no_name()
    {
        await factory.AddTenantAsync("sleepy", "Sleepy Realty", TenantStatus.Suspended, "sleepy.test");
        var response = await factory.ClientFor("sleepy.test", SearchFactory.Deployed()).GetAsync("/");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.NotNull(response.Headers.RetryAfter);
        Assert.DoesNotContain("Sleepy", await response.Content.ReadAsStringAsync());
        var viaKey = await factory.ClientFor("platform.test", SearchFactory.Deployed("platform.test")).GetAsync("/?account=sleepy");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, viaKey.StatusCode);
    }

    [Fact]
    public async Task Seeded_beautifulday_has_blank_contact_details_and_the_layout_renders_none_of_them()
    {
        var doc = Parse(await factory.CreateClient().GetStringAsync("/"));
        Assert.NotNull(doc.QuerySelector(".site-footer__name"));
        foreach (var selector in new[] { ".site-footer__phone", ".site-footer__email", ".site-footer__address", ".site-footer__license" })
            Assert.Null(doc.QuerySelector(selector));
    }

    [Fact]
    public async Task Stored_contact_details_are_rendered()
    {
        var id = await factory.AddTenantAsync("detailed", "Detailed Realty", TenantStatus.Active, "detailed.test");
        await factory.WithDbAsync(async db =>
        {
            var t = await db.Tenants.FindAsync(id);
            t!.Phone = "985-555-0100"; t.Email = "hello@detailed.test"; t.Street = "1 Sample Way"; t.City = "Houma"; t.State = "LA"; t.Postal = "70360"; t.LicenseText = "License 123";
            return await db.SaveChangesAsync();
        });
        var doc = Parse(await factory.ClientFor("detailed.test", SearchFactory.Deployed()).GetStringAsync("/"));
        Assert.Equal("985-555-0100", doc.QuerySelector(".site-footer__phone")?.TextContent);
        Assert.Equal("hello@detailed.test", doc.QuerySelector(".site-footer__email")?.TextContent);
        Assert.Contains("Houma, LA 70360", doc.QuerySelector(".site-footer__address")!.TextContent);
        Assert.Equal("License 123", doc.QuerySelector(".site-footer__license")?.TextContent);
    }

    [Fact]
    public async Task Static_assets_answer_on_any_host()
    {
        var client = factory.ClientFor("nobody.test", SearchFactory.Deployed());
        var response = await client.GetAsync("/css/search.css");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Development_serves_the_demo_tenant_through_the_query_on_localhost()
    {
        var doc = Parse(await factory.CreateClient().GetStringAsync("/?account=demo"));
        Assert.Equal("Search homes for sale · Demo Realty", doc.QuerySelector("title")?.TextContent);
    }
}
