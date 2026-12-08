using AngleSharp.Html.Parser;

namespace ListingSearch.Tests;

public class HomeTests : IClassFixture<SearchFactory>
{
    private readonly SearchFactory _factory;

    public HomeTests(SearchFactory factory) => _factory = factory;

    [Fact]
    public async Task Home_serves_heading_and_contract_version()
    {
        var client = _factory.CreateClient();
        var response = await client.GetAsync("/");
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        var doc = new HtmlParser().ParseDocument(html);
        Assert.Equal("Listing search", doc.QuerySelector("h1")?.TextContent);
        Assert.Contains("URL contract version 1", doc.Body!.TextContent);
    }

    [Fact]
    public async Task Home_has_no_script_element()
    {
        var client = _factory.CreateClient();
        var html = await client.GetStringAsync("/");
        var doc = new HtmlParser().ParseDocument(html);
        Assert.Empty(doc.QuerySelectorAll("script"));
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Healthz_is_healthy()
    {
        var client = _factory.CreateClient();
        var response = await client.GetAsync("/healthz");
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
    }
}
