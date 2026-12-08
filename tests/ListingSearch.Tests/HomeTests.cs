using AngleSharp.Html.Parser;

namespace ListingSearch.Tests;

public class HomeTests(SearchFactory factory) : IClassFixture<SearchFactory>
{
    [Fact]
    public async Task Home_on_localhost_is_the_default_tenants_stub()
    {
        var client = factory.CreateClient();
        var response = await client.GetAsync("/");
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        var doc = new HtmlParser().ParseDocument(await response.Content.ReadAsStringAsync());
        Assert.Equal("Search homes for sale · Beautiful Day Realty", doc.QuerySelector("title")?.TextContent);
        Assert.Contains("Listings are being set up.", doc.Body!.TextContent);
        Assert.DoesNotContain("URL contract version", doc.Body.TextContent);
    }

    [Fact]
    public async Task Home_has_no_script_element()
    {
        var client = factory.CreateClient();
        var html = await client.GetStringAsync("/");
        var doc = new HtmlParser().ParseDocument(html);
        Assert.Empty(doc.QuerySelectorAll("script"));
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Healthz_is_healthy()
    {
        var client = factory.CreateClient();
        var response = await client.GetAsync("/healthz");
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
    }
}
