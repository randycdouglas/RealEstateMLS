using System.Net;
using System.Text.Json;
using ListingSearch.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace ListingSearch.Tests;

/// <summary><c>/internal/tenants/{key}/offices</c> (L10-R): the owner's lookup and save of the tenant's own office IDs.</summary>
public sealed class OfficeEndpointTests : IClassFixture<SearchDataFactory>, IAsyncLifetime
{
    private const string SettingsToken = "test-settings-token-0123456789-abcdefghijk";
    private readonly SearchDataFactory _factory;

    public OfficeEndpointTests(SearchDataFactory factory) => _factory = factory;

    public async Task InitializeAsync() => await _factory.WithDbAsync(async db =>
    {
        if (await db.Listings.AnyAsync(l => l.ListingId == "OFC-1")) return 0;
        Listing Row(string id, int source, string office, string? name, string bucket, bool removed = false) => new()
        {
            SourceId = source, ListingKey = "KEY-" + id, ListingId = id, StandardStatus = "Active", PropertyType = bucket == "rental" ? "Residential Lease" : "Residential", TypeBucket = bucket,
            ListPrice = 1000, ModificationTimestamp = SearchFixture.Now, ListOfficeMlsId = office, ListOfficeName = name, Removed = removed, AddressSlug = "", FirstSeenUtc = SearchFixture.Now, LastSeenUtc = SearchFixture.Now
        };
        var src = _factory.Data.SourceId;
        db.Listings.AddRange(
            Row("OFC-1", src, "SR-1", "Searcher Realty", "house"), Row("OFC-2", src, "SR-1", "Searcher Realty", "house"), Row("OFC-3", src, "SR-1", "Searcher Realty", "rental"),
            Row("OFC-4", src, "SR-1", "Searcher Realty", "house", removed: true),
            Row("OFC-5", src, "SR-2", "Searcher Realty Rentals", "rental"), Row("OFC-6", src, "BAY-1", "Bayou Homes", "house"),
            Row("OFC-7", _factory.Data.OtherSourceId, "SR-1", "Searcher Realty", "house"));
        await db.SaveChangesAsync();
        return 0;
    });

    public Task DisposeAsync() => Task.CompletedTask;

    private HttpClient Client() => _factory.ClientFor("localhost", new Dictionary<string, string?> { ["Internal:SettingsToken"] = SettingsToken });

    private static HttpRequestMessage Req(HttpMethod method, string key, string? token, string? body = null, string query = "")
    {
        var request = new HttpRequestMessage(method, $"/internal/tenants/{key}/offices{query}");
        if (token is not null) request.Headers.Add("X-Internal-Token", token);
        if (body is not null) request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        return request;
    }

    private Task Reset(string? ids = null) => _factory.WithDbAsync(async db => await db.Tenants.Where(t => t.Key == "searcher").ExecuteUpdateAsync(s => s.SetProperty(x => x.OfficeMlsIds, ids)));
    private Task<string?> Stored() => _factory.WithDbAsync(db => db.Tenants.Where(t => t.Key == "searcher").Select(t => t.OfficeMlsIds).SingleAsync());

    private static async Task<JsonDocument> Json(HttpResponseMessage response) => JsonDocument.Parse(await response.Content.ReadAsStringAsync());

    [Fact]
    public async Task Without_a_right_or_long_enough_token_it_is_the_ordinary_404()
    {
        var client = Client();
        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Post })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(Req(method, "searcher", null, "{\"officeIds\":[]}"))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(Req(method, "searcher", SettingsToken + "x", "{\"officeIds\":[]}"))).StatusCode);
        }
        const string shortToken = "short-settings-1234567890";
        var shortClient = _factory.ClientFor("localhost", new Dictionary<string, string?> { ["Internal:SettingsToken"] = shortToken });
        Assert.Equal(HttpStatusCode.NotFound, (await shortClient.SendAsync(Req(HttpMethod.Get, "searcher", shortToken))).StatusCode);
    }

    [Fact]
    public async Task Get_reports_the_offices_matching_the_tenant_name_with_counts_and_never_a_token()
    {
        await Reset();
        var response = await Client().SendAsync(Req(HttpMethod.Get, "searcher", SettingsToken));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var text = await response.Content.ReadAsStringAsync();
        using var json = JsonDocument.Parse(text);
        var root = json.RootElement;
        Assert.Equal("searcher", root.GetProperty("tenant").GetString());
        Assert.Empty(root.GetProperty("officeIds").EnumerateArray());
        Assert.Empty(root.GetProperty("configured").EnumerateArray());
        Assert.Equal("Searcher Realty", root.GetProperty("matchedOn").GetString());
        var matches = root.GetProperty("matches").EnumerateArray().ToList();
        Assert.Equal(["SR-1", "SR-2"], matches.Select(m => m.GetProperty("id").GetString()).ToList());
        Assert.Equal(("Searcher Realty", 3, 1), (matches[0].GetProperty("name").GetString(), matches[0].GetProperty("listings").GetInt32(), matches[0].GetProperty("rentals").GetInt32()));
        Assert.Equal(("Searcher Realty Rentals", 1, 1), (matches[1].GetProperty("name").GetString(), matches[1].GetProperty("listings").GetInt32(), matches[1].GetProperty("rentals").GetInt32()));
        Assert.DoesNotContain(SettingsToken, text);
        Assert.DoesNotContain(SearchFactory.TestToken, text);
    }

    [Fact]
    public async Task Post_stores_the_normalized_list_and_reports_each_configured_id_zeros_included()
    {
        await Reset();
        var response = await Client().SendAsync(Req(HttpMethod.Post, "searcher", SettingsToken, "{\"officeIds\":[\"sr-1\",\" SR-2 \",\"SR-1\",\"\",\"NOPE-1\"]}"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal("sr-1,SR-2,NOPE-1", await Stored());
        using var json = await Json(response);
        var configured = json.RootElement.GetProperty("configured").EnumerateArray().ToList();
        Assert.Equal(["sr-1", "SR-2", "NOPE-1"], configured.Select(c => c.GetProperty("id").GetString()).ToList());
        Assert.Equal(("Searcher Realty", 3, 1), (configured[0].GetProperty("name").GetString(), configured[0].GetProperty("listings").GetInt32(), configured[0].GetProperty("rentals").GetInt32()));
        Assert.Equal((JsonValueKind.Null, 0, 0), (configured[2].GetProperty("name").ValueKind, configured[2].GetProperty("listings").GetInt32(), configured[2].GetProperty("rentals").GetInt32()));

        var cleared = await Client().SendAsync(Req(HttpMethod.Post, "searcher", SettingsToken, "{\"officeIds\":[]}"));
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Null(await Stored());
    }

    [Fact]
    public async Task A_bad_id_or_body_is_a_400_and_nothing_is_written()
    {
        await Reset("KEEP-1");
        var client = Client();
        var bad = await client.SendAsync(Req(HttpMethod.Post, "searcher", SettingsToken, "{\"officeIds\":[\"OK-1\",\"Evil (x)\"]}"));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Contains("'Evil (x)' has a character an office ID cannot have.", await bad.Content.ReadAsStringAsync());
        var many = await client.SendAsync(Req(HttpMethod.Post, "searcher", SettingsToken, "{\"officeIds\":[\"A\",\"B\",\"C\",\"D\",\"E\",\"F\"]}"));
        Assert.Equal(HttpStatusCode.BadRequest, many.StatusCode);
        Assert.Contains("Enter up to 5 office IDs.", await many.Content.ReadAsStringAsync());
        foreach (var body in new[] { "nope", "{\"parishes\":[]}", "{\"officeIds\":[1]}", "{\"officeIds\":\"A\"}", "{\"officeIds\":[\"" + new string('a', 9000) + "\"]}" })
        {
            var response = await client.SendAsync(Req(HttpMethod.Post, "searcher", SettingsToken, body));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains("Send a list of office IDs.", await response.Content.ReadAsStringAsync());
        }
        Assert.Equal("KEEP-1", await Stored());
        await Reset();
    }

    [Fact]
    public async Task An_unknown_tenant_is_a_404_and_the_job_token_also_works()
    {
        var client = Client();
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(Req(HttpMethod.Get, "nobody", SettingsToken))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(Req(HttpMethod.Post, "nobody", SettingsToken, "{\"officeIds\":[]}"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Req(HttpMethod.Get, "searcher", SearchFactory.TestToken))).StatusCode);
    }

    [Fact]
    public async Task A_typed_name_searches_by_that_name_and_a_two_character_one_falls_back_to_the_tenant_name()
    {
        var client = Client();
        using (var json = await Json(await client.SendAsync(Req(HttpMethod.Get, "searcher", SettingsToken, query: "?name=%20Bayou%20"))))
        {
            Assert.Equal("Bayou", json.RootElement.GetProperty("matchedOn").GetString());
            Assert.Equal(["BAY-1"], json.RootElement.GetProperty("matches").EnumerateArray().Select(m => m.GetProperty("id").GetString()).ToList());
        }
        using (var json = await Json(await client.SendAsync(Req(HttpMethod.Get, "searcher", SettingsToken, query: "?name=Ba"))))
            Assert.Equal("Searcher Realty", json.RootElement.GetProperty("matchedOn").GetString());
        using (var json = await Json(await client.SendAsync(Req(HttpMethod.Get, "searcher", SettingsToken, query: "?name=" + new string('a', 81)))))
            Assert.Equal("Searcher Realty", json.RootElement.GetProperty("matchedOn").GetString());
    }
}
