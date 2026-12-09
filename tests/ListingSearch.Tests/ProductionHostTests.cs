using System.Net;
using AngleSharp.Html.Parser;
using ListingSearch.Web.Data;

namespace ListingSearch.Tests;

/// <summary>Host rules in Production (D1 acceptance, Hosts).</summary>
public sealed class ProductionHostTests : IAsyncLifetime
{
    private readonly ProductionSearchFactory _factory = new(new Dictionary<string, string?> { ["Tenancy:PlatformHosts:0"] = "site000000.siteasp.net" });

    public async Task InitializeAsync() => await _factory.SyncAsync();

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    private static async Task AssertPlain404(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.StartsWith("text/plain", response.Content.Headers.ContentType?.MediaType + "");
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal("Not found", body);
        Assert.DoesNotContain("<html", body, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("/admin")]
    [InlineData("/account/login")]
    public async Task Admin_and_account_paths_are_404_on_the_tenant_host(string path) =>
        Assert.Equal(HttpStatusCode.NotFound, (await _factory.ClientFor().GetAsync(path)).StatusCode);

    [Fact]
    public async Task The_account_query_is_ignored_on_the_tenant_host()
    {
        var doc = new HtmlParser().ParseDocument(await _factory.ClientFor().GetStringAsync("/?account=demo"));
        Assert.Equal("Beautiful Day Realty", doc.QuerySelector(".site-header img.brand-logo")?.GetAttribute("alt"));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/search")]
    [InlineData("/listing/SAMPLE-100000")]
    public async Task The_admin_only_host_serves_a_plain_404_for_public_pages(string path) =>
        await AssertPlain404(await _factory.ClientFor(ProductionSearchFactory.AdminHost).GetAsync(path));

    [Fact]
    public async Task The_admin_only_host_answers_health_and_a_closed_robots_txt()
    {
        var client = _factory.ClientFor(ProductionSearchFactory.AdminHost);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/healthz")).StatusCode);
        var robots = await client.GetAsync("/robots.txt");
        Assert.Equal(HttpStatusCode.OK, robots.StatusCode);
        Assert.Equal("User-agent: *\nDisallow: /\n", (await robots.Content.ReadAsStringAsync()).Replace("\r\n", "\n"));
    }

    [Theory]
    [InlineData("unknown.example.com")]
    [InlineData("203.0.113.9")]
    public async Task An_unknown_host_and_the_bare_ip_address_are_a_plain_404(string host) =>
        await AssertPlain404(await _factory.ClientFor(host).GetAsync("/"));

    [Fact]
    public async Task A_platform_host_serves_the_tenant_by_key_with_canonical_links_on_the_tenant_host_and_never_redirects()
    {
        var client = _factory.ClientFor("site000000.siteasp.net");
        var response = await client.GetAsync("/?account=beautifulday");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var doc = new HtmlParser().ParseDocument(await response.Content.ReadAsStringAsync());
        Assert.StartsWith("https://search.beautifuldayrealty.com", doc.QuerySelector("link[rel=canonical]")!.GetAttribute("href"));

        var platform = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, platform.StatusCode);
        Assert.DoesNotContain("Search homes", await platform.Content.ReadAsStringAsync());
        Assert.Null(platform.Headers.Location);
    }

    [Fact]
    public async Task The_shipped_platform_host_serves_the_tenant_too()
    {
        using var shipped = new ProductionSearchFactory();
        var response = await shipped.ClientFor("site116128.siteasp.net").GetAsync("/?account=beautifulday");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Path_mode_keeps_the_tenant_site_and_the_admin_path_is_an_ordinary_404()
    {
        using var pathMode = new ProductionSearchFactory(new Dictionary<string, string?> { ["Admin:Hosts:0"] = ProductionSearchFactory.TenantHost }, existingDatabase: _factory.DatabaseName,
            keyPath: _factory.KeyPath, mediaPath: _factory.MediaPath);
        var client = pathMode.ClientFor();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/")).StatusCode);
        var admin = await client.GetAsync("/admin");
        Assert.Equal(HttpStatusCode.NotFound, admin.StatusCode);
    }
}
