using System.Net;
using ListingSearch.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace ListingSearch.Tests;

public class InternalEndpointTests : IClassFixture<SearchFactory>
{
    private readonly SearchFactory _factory;
    public InternalEndpointTests(SearchFactory factory) => _factory = factory;

    private static HttpRequestMessage Post(string? token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/internal/run/sync");
        if (token is not null) request.Headers.Add("X-Internal-Token", token);
        return request;
    }

    [Fact]
    public async Task Without_the_header_or_with_a_wrong_token_it_is_the_ordinary_404()
    {
        var client = _factory.ClientFor("localhost");
        var none = await client.SendAsync(Post(null));
        Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        var wrong = await client.SendAsync(Post(SearchFactory.TestToken + "x"));
        Assert.Equal(HttpStatusCode.NotFound, wrong.StatusCode);
        Assert.Equal(await none.Content.ReadAsStringAsync(), await wrong.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_configured_token_shorter_than_32_characters_never_works()
    {
        const string shortToken = "short-token-1234567890";
        var client = _factory.ClientFor("localhost", new Dictionary<string, string?> { ["Internal:JobToken"] = shortToken });
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(Post(shortToken))).StatusCode);
    }

    [Fact]
    public async Task No_configured_token_means_404_even_for_an_empty_header()
    {
        var client = _factory.ClientFor("localhost", new Dictionary<string, string?> { ["Internal:JobToken"] = "" });
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(Post(""))).StatusCode);
    }

    [Fact]
    public async Task The_right_token_runs_a_sync_of_every_enabled_source_and_reports_it()
    {
        var client = _factory.ClientFor("localhost");
        var response = await client.SendAsync(Post(SearchFactory.TestToken));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.Contains("sample-houma: Success", text);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var live = await _factory.WithDbAsync(db => db.Listings.CountAsync(l => !l.Removed));
        Assert.InRange(live, 280, 320);
    }
}
