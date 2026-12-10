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

    // ---- Listing area (L10-A) ----

    private const string SettingsToken = "test-settings-token-0123456789-abcdefghijk";

    private HttpClient Area() => _factory.ClientFor("localhost", new Dictionary<string, string?> { ["Internal:SettingsToken"] = SettingsToken });

    private static HttpRequestMessage AreaRequest(HttpMethod method, string code, string? token, string? body = null)
    {
        var request = new HttpRequestMessage(method, $"/internal/sources/{code}/area");
        if (token is not null) request.Headers.Add("X-Internal-Token", token);
        if (body is not null) request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        return request;
    }

    [Fact]
    public async Task The_area_endpoints_are_the_ordinary_404_without_a_right_or_long_enough_token()
    {
        var client = Area();
        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Post })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(AreaRequest(method, "roam", null, "{\"parishes\":[]}"))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(AreaRequest(method, "roam", SettingsToken + "x", "{\"parishes\":[]}"))).StatusCode);
        }
        const string shortToken = "short-settings-1234567890";
        var shortClient = _factory.ClientFor("localhost", new Dictionary<string, string?> { ["Internal:SettingsToken"] = shortToken });
        Assert.Equal(HttpStatusCode.NotFound, (await shortClient.SendAsync(AreaRequest(HttpMethod.Get, "roam", shortToken))).StatusCode);
    }

    [Fact]
    public async Task Get_reports_the_area_status_with_a_zero_for_a_parish_with_no_listings_and_never_a_token()
    {
        var client = Area();
        var response = await client.SendAsync(AreaRequest(HttpMethod.Get, "roam", SettingsToken));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var text = await response.Content.ReadAsStringAsync();
        using var json = System.Text.Json.JsonDocument.Parse(text);
        var root = json.RootElement;
        Assert.Equal("roam", root.GetProperty("source").GetString());
        Assert.False(root.GetProperty("everywhere").GetBoolean());
        Assert.Equal(["Assumption", "Lafourche", "St. Mary", "Terrebonne"], root.GetProperty("parishes").EnumerateArray().Select(p => p.GetString()).ToList());
        Assert.True(root.GetProperty("pending").GetBoolean());
        Assert.False(root.GetProperty("running").GetBoolean());
        Assert.False(root.GetProperty("lastPassFailed").GetBoolean());
        Assert.Equal(0, root.GetProperty("listings").GetInt32());
        var by = root.GetProperty("byParish").EnumerateArray().ToList();
        Assert.Equal(4, by.Count);
        Assert.All(by, p => Assert.Equal(0, p.GetProperty("listings").GetInt32()));
        Assert.DoesNotContain(SettingsToken, text);
        Assert.DoesNotContain(SearchFactory.TestToken, text);
    }

    [Fact]
    public async Task Post_stores_the_canonical_list_marks_it_pending_and_everywhere_clears_it()
    {
        var client = Area();
        var response = await client.SendAsync(AreaRequest(HttpMethod.Post, "roam", SettingsToken, "{\"parishes\":[\"terrebonne\",\"St.  Mary\",\"Terrebonne\",\" \"]}"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var text = await response.Content.ReadAsStringAsync();
        Assert.Contains("\"pending\":true", text);
        Assert.DoesNotContain(SettingsToken, text);
        var stored = await _factory.WithDbAsync(db => db.ListingSources.Where(s => s.Code == "roam").Select(s => new { s.CountyOrParishFilter, s.SyncedCountyOrParishFilter }).SingleAsync());
        Assert.Equal("St. Mary,terrebonne", stored.CountyOrParishFilter);
        Assert.Null(stored.SyncedCountyOrParishFilter);   // the endpoint never writes the synced column

        var all = await client.SendAsync(AreaRequest(HttpMethod.Post, "roam", SettingsToken, "{\"parishes\":[]}"));
        Assert.Equal(HttpStatusCode.OK, all.StatusCode);
        Assert.Contains("\"everywhere\":true", await all.Content.ReadAsStringAsync());
        Assert.Null(await _factory.WithDbAsync(db => db.ListingSources.Where(s => s.Code == "roam").Select(s => s.CountyOrParishFilter).SingleAsync()));
        // Leave the shared database as seeded for the other tests of this class.
        await _factory.WithDbAsync(async db => await db.ListingSources.Where(s => s.Code == "roam").ExecuteUpdateAsync(s => s.SetProperty(x => x.CountyOrParishFilter, Seeder.LocalParishes)));
    }

    [Fact]
    public async Task A_bad_name_is_a_400_with_a_sentence_and_nothing_is_written()
    {
        var before = await _factory.WithDbAsync(db => db.ListingSources.Where(s => s.Code == "roam").Select(s => s.CountyOrParishFilter).SingleAsync());
        var client = Area();
        var bad = await client.SendAsync(AreaRequest(HttpMethod.Post, "roam", SettingsToken, "{\"parishes\":[\"Lafourche\",\"Evil (x)\"]}"));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Contains("'Evil (x)' has a character a parish name cannot have.", await bad.Content.ReadAsStringAsync());
        var many = string.Join(",", Enumerable.Range(1, 21).Select(n => $"\"P{n}\""));
        var tooMany = await client.SendAsync(AreaRequest(HttpMethod.Post, "roam", SettingsToken, "{\"parishes\":[" + many + "]}"));
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        Assert.Contains("Enter up to 20 parishes.", await tooMany.Content.ReadAsStringAsync());
        var notJson = await client.SendAsync(AreaRequest(HttpMethod.Post, "roam", SettingsToken, "nope"));
        Assert.Equal(HttpStatusCode.BadRequest, notJson.StatusCode);
        var huge = await client.SendAsync(AreaRequest(HttpMethod.Post, "roam", SettingsToken, "{\"parishes\":[\"" + new string('a', 9000) + "\"]}"));
        Assert.Equal(HttpStatusCode.BadRequest, huge.StatusCode);
        Assert.Equal(before, await _factory.WithDbAsync(db => db.ListingSources.Where(s => s.Code == "roam").Select(s => s.CountyOrParishFilter).SingleAsync()));
    }

    [Fact]
    public async Task An_unknown_source_or_the_sample_source_is_a_404_and_the_job_token_also_works()
    {
        var client = Area();
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(AreaRequest(HttpMethod.Get, "nope", SettingsToken))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(AreaRequest(HttpMethod.Get, "sample-houma", SettingsToken))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(AreaRequest(HttpMethod.Post, "sample-houma", SettingsToken, "{\"parishes\":[]}"))).StatusCode);
        var viaJob = await client.SendAsync(AreaRequest(HttpMethod.Get, "roam", SearchFactory.TestToken));
        Assert.Equal(HttpStatusCode.OK, viaJob.StatusCode);
        // The settings token cannot run a job.
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(Post(SettingsToken))).StatusCode);
    }
}
