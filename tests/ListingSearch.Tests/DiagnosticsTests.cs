using ListingSearch.Web.Data;
using Microsoft.EntityFrameworkCore;
using System.Net;

namespace ListingSearch.Tests;

/// <summary><c>/internal/diag</c> (D1.3).</summary>
public sealed class DiagnosticsTests : IAsyncLifetime
{
    private readonly ProductionSearchFactory _factory = new();

    public async Task InitializeAsync() => await _factory.SyncAsync();

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    private static HttpRequestMessage Get(string? token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/internal/diag");
        if (token is not null) request.Headers.Add("X-Internal-Token", token);
        return request;
    }

    [Fact]
    public async Task It_is_404_without_a_header_with_a_wrong_header_and_with_a_short_token()
    {
        var client = _factory.ClientFor();
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(Get(null))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(Get(SearchFactory.TestToken + "x"))).StatusCode);

        const string shortToken = "short-token-1234567890";
        using var shortFactory = new ProductionSearchFactory(new Dictionary<string, string?> { ["Internal:JobToken"] = shortToken });
        Assert.Equal(HttpStatusCode.NotFound, (await shortFactory.ClientFor().SendAsync(Get(shortToken))).StatusCode);
    }

    [Fact]
    public async Task It_reports_the_host_and_never_a_secret()
    {
        var response = await _factory.ClientFor(remote: ProductionSearchFactory.CloudflareAddress).SendAsync(Get(SearchFactory.TestToken));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.StartsWith("text/plain", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var text = await response.Content.ReadAsStringAsync();

        Assert.Contains("environment: Production", text);
        Assert.Contains("scheme: https", text);
        Assert.Contains("host: search.beautifuldayrealty.com", text);
        Assert.Contains("host kind: tenant", text);
        Assert.Contains("tenant: beautifulday", text);
        Assert.Contains("canonical origin: https://search.beautifuldayrealty.com", text);
        Assert.Contains("remote: 104.16.0.1", text);
        Assert.Contains("remote trusted: yes", text);
        Assert.Contains("X-Forwarded-Proto: absent", text);
        Assert.Contains("CF-Connecting-IP: absent", text);
        Assert.Contains("client address: 104.16.0.1", text);
        Assert.Contains("launch approved: false", text);
        Assert.Contains("indexable: no", text);
        Assert.Contains("(writable)", text);
        Assert.Contains("pending: 0", text);
        Assert.Matches(@"migrations applied: [1-9]", text);
        Assert.Matches(@"source sample-houma: listings \d+, last success \d{4}-\d\d-\d\d \d\d:\d\d:\d\dZ, last error no, enabled yes, running no, area everywhere", text);
        Assert.Contains("cutover: beautifulday -> roam: waiting for token", text);
        Assert.Contains("source roam: ", text);
        Assert.Matches(@"source roam: .*, area 4 parishes \(change pending\)", text);

        Assert.DoesNotContain(_factory.ConnectionString, text);
        Assert.DoesNotContain(SearchFactory.TestToken, text);
        Assert.DoesNotContain("Password", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("User Id", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Trusted_Connection", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_client_address_follows_the_cloudflare_header_only_from_a_trusted_remote()
    {
        var trusted = _factory.ClientFor(remote: ProductionSearchFactory.CloudflareAddress);
        trusted.DefaultRequestHeaders.Add("CF-Connecting-IP", "203.0.113.7");
        trusted.DefaultRequestHeaders.Add("X-Forwarded-For", "198.51.100.1");
        var text = await _factory.DiagAsync(trusted);
        Assert.Contains("client address: 203.0.113.7", text);
        Assert.Contains("CF-Connecting-IP: 203.0.113.7", text);
        Assert.Contains("X-Forwarded-For: 198.51.100.1", text);

        var untrusted = _factory.ClientFor(remote: "8.8.8.8");
        untrusted.DefaultRequestHeaders.Add("CF-Connecting-IP", "203.0.113.7");
        var other = await _factory.DiagAsync(untrusted);
        Assert.Contains("remote trusted: no", other);
        Assert.Contains("client address: 8.8.8.8", other);
    }

    [Fact]
    public async Task The_host_kinds_are_listed_per_host()
    {
        Assert.Contains("host kind: admin", await _factory.DiagAsync(_factory.ClientFor(ProductionSearchFactory.AdminHost)));
        Assert.Contains("host kind: platform", await _factory.DiagAsync(_factory.ClientFor("site116128.siteasp.net")));
        Assert.Contains("host kind: unknown", await _factory.DiagAsync(_factory.ClientFor("nowhere.example.com")));
        var platform = await _factory.DiagAsync(_factory.ClientFor("site116128.siteasp.net"));
        Assert.Contains("tenant: none", platform);
    }

    [Fact]
    public async Task A_source_with_rentals_lists_how_their_lease_frequency_is_recorded()
    {
        await _factory.WithDbAsync(async db =>
        {
            var roam = await db.ListingSources.SingleAsync(s => s.Code == "roam");
            Listing Rent(string id, string? frequency, bool removed = false) => new()
            {
                SourceId = roam.Id, ListingKey = "K-" + id, ListingId = id, StandardStatus = "Active", ListPrice = 1000, TypeBucket = "rental", LeaseAmountFrequency = frequency,
                ModificationTimestamp = DateTime.UtcNow, AddressSlug = "", Removed = removed, FirstSeenUtc = DateTime.UtcNow, LastSeenUtc = DateTime.UtcNow
            };
            db.Listings.AddRange(Rent("D1", "Monthly"), Rent("D2", "Monthly"), Rent("D3", null), Rent("D4", "Annually"), Rent("D5", "Weekly", removed: true));
            await db.SaveChangesAsync();
            return 0;
        });
        var text = await _factory.DiagAsync(_factory.ClientFor());
        Assert.Contains("source roam lease frequency: Monthly 2, (blank) 1, Annually 1\n", text);
        Assert.DoesNotContain("Weekly", text);
    }
}
