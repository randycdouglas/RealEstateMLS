using System.Net;
using ListingSearch.Web.Common;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Primitives;

namespace ListingSearch.Tests;

/// <summary>TrustedProxies and ClientAddress with the Production settings (D1.2).</summary>
public class ProxyTests
{
    private static TrustedProxies Production()
    {
        var config = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(RepoRoot.Path, "src", "ListingSearch.Web", "appsettings.Production.json"), optional: false).Build();
        return new TrustedProxies(config);
    }

    [Theory]
    [InlineData("104.16.0.1", true)]
    [InlineData("::ffff:104.16.0.1", true)]
    [InlineData("2606:4700::1", true)]
    [InlineData("8.8.8.8", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("::1", false)]
    public void Cloudflare_addresses_are_trusted_and_others_are_not(string address, bool expected) =>
        Assert.Equal(expected, Production().IsTrusted(IPAddress.Parse(address)));

    [Fact]
    public void Nothing_is_trusted_by_default_and_a_null_address_never_is()
    {
        var none = new TrustedProxies(new ConfigurationBuilder().Build());
        Assert.True(none.IsEmpty);
        Assert.False(none.IsTrusted(IPAddress.Parse("104.16.0.1")));
        Assert.False(Production().IsTrusted(null));
    }

    [Fact]
    public void A_malformed_entry_is_skipped_and_reported()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["ForwardedHeaders:KnownNetworks:0"] = "nope", ["ForwardedHeaders:KnownNetworks:1"] = "10.0.0.0/8", ["ForwardedHeaders:KnownProxies:0"] = "also nope" }).Build();
        var trusted = new TrustedProxies(config);
        Assert.Equal(2, trusted.Errors.Count);
        Assert.True(trusted.IsTrusted(IPAddress.Parse("10.1.2.3")));
    }

    private static readonly IPAddress Cloudflare = IPAddress.Parse("104.16.0.1");
    private static readonly IPAddress Visitor = IPAddress.Parse("203.0.113.7");
    private static readonly IPAddress Stranger = IPAddress.Parse("198.51.100.4");

    [Fact]
    public void A_trusted_remote_with_a_valid_header_gives_the_header_address() =>
        Assert.Equal(Visitor, ClientAddress.Resolve(Cloudflare, new StringValues("203.0.113.7"), Production()));

    [Fact]
    public void A_trusted_remote_with_an_ipv6_header_gives_that_address() =>
        Assert.Equal(IPAddress.Parse("2001:db8::7"), ClientAddress.Resolve(Cloudflare, new StringValues("2001:db8::7"), Production()));

    [Fact]
    public void An_untrusted_remote_keeps_its_own_address_whatever_the_header_says() =>
        Assert.Equal(Stranger, ClientAddress.Resolve(Stranger, new StringValues("203.0.113.7"), Production()));

    [Theory]
    [InlineData("")]
    [InlineData("not-an-ip")]
    [InlineData("1")]
    [InlineData("203.0.113.7, 203.0.113.8")]
    public void A_trusted_remote_with_a_missing_or_malformed_header_keeps_the_remote_address(string header) =>
        Assert.Equal(Cloudflare, ClientAddress.Resolve(Cloudflare, header.Length == 0 ? StringValues.Empty : new StringValues(header), Production()));

    [Fact]
    public void A_header_sent_twice_is_multi_valued_and_ignored() =>
        Assert.Equal(Cloudflare, ClientAddress.Resolve(Cloudflare, new StringValues(["203.0.113.7", "203.0.113.8"]), Production()));

    [Fact]
    public void X_Forwarded_For_alone_never_changes_the_result()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = Cloudflare;
        context.Request.Headers["X-Forwarded-For"] = "203.0.113.7";
        Assert.Equal(Cloudflare, ClientAddress.Resolve(context, Production()));
        context.Request.Headers[ClientAddress.Header] = "203.0.113.9";
        Assert.Equal(IPAddress.Parse("203.0.113.9"), ClientAddress.Resolve(context, Production()));
    }
}

/// <summary>HTTPS redirection, HSTS and the static headers behind the proxy (D1.2).</summary>
public sealed class ProductionHttpsTests : IDisposable
{
    /// <summary>The policy every production response carries with the shipped photo hosts (L16 4.1).</summary>
    public const string ProductionCsp = "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' https://cdn.photos.sparkplatform.com https://sparkmark-cdn.flexmls.cloud; font-src 'self'; connect-src 'self'; frame-src https://www.openstreetmap.org; form-action 'self'; base-uri 'self'; frame-ancestors 'none'; object-src 'none'";

    private readonly ProductionSearchFactory _factory = new();
    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Plain_http_from_an_untrusted_address_is_308_to_https_with_no_port()
    {
        var response = await _factory.ClientFor(https: false, remote: "8.8.8.8").GetAsync("/search?beds=3");
        Assert.Equal(HttpStatusCode.PermanentRedirect, response.StatusCode);
        Assert.Equal("https://search.beautifuldayrealty.com/search?beds=3", response.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Plain_http_from_a_trusted_address_that_says_it_was_https_is_200()
    {
        var client = _factory.ClientFor(https: false, remote: ProductionSearchFactory.CloudflareAddress);
        client.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/")).StatusCode);
    }

    [Fact]
    public async Task The_forwarded_proto_header_from_an_untrusted_address_is_not_believed()
    {
        var client = _factory.ClientFor(https: false, remote: "8.8.8.8");
        client.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
        Assert.Equal(HttpStatusCode.PermanentRedirect, (await client.GetAsync("/")).StatusCode);
    }

    [Fact]
    public async Task Https_from_a_trusted_address_that_says_http_is_redirected_once()
    {
        var client = _factory.ClientFor(https: true, remote: ProductionSearchFactory.CloudflareAddress);
        client.DefaultRequestHeaders.Add("X-Forwarded-Proto", "http");
        var response = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.PermanentRedirect, response.StatusCode);
        Assert.Equal("https://search.beautifuldayrealty.com/", response.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Https_responses_carry_hsts_without_subdomains_the_static_headers_and_the_csp()
    {
        var response = await _factory.ClientFor().GetAsync("/healthz");
        Assert.Equal("max-age=2592000", string.Join(",", response.Headers.GetValues("Strict-Transport-Security")));
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("strict-origin-when-cross-origin", response.Headers.GetValues("Referrer-Policy").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal(ProductionCsp, response.Headers.GetValues("Content-Security-Policy").Single());
    }

    [Fact]
    public async Task With_both_switches_off_there_is_neither_redirect_nor_hsts()
    {
        var off = new Dictionary<string, string?> { ["Security:HttpsRedirect"] = "false", ["Security:Hsts"] = "false" };
        using var factory = new ProductionSearchFactory(off);
        var client = factory.ClientFor(https: false);
        var response = await client.GetAsync("/healthz");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(response.Headers.Contains("Strict-Transport-Security"));
    }
}
