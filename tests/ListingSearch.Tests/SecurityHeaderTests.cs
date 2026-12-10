using System.Net;
using AngleSharp.Html.Parser;
using ListingSearch.Web.Common;
using Microsoft.Extensions.Configuration;

namespace ListingSearch.Tests;

/// <summary>The Content-Security-Policy as a pure function of configuration (L16 4.1).</summary>
public class ContentSecurityPolicyTests
{
    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value)).Build();

    private static string Img(string csp) => csp.Split("; ").Single(p => p.StartsWith("img-src ")).Substring("img-src ".Length);

    [Fact]
    public void Photo_hosts_come_from_every_sources_media_hosts_once_sorted()
    {
        var csp = ContentSecurityPolicy.Build(Config(("Sources:a:MediaHosts:0", "b.example.com"), ("Sources:a:MediaHosts:1", "a.example.com"), ("Sources:b:MediaHosts:0", "a.example.com")), false);
        Assert.Equal("'self' https://a.example.com https://b.example.com", Img(csp));
        Assert.Equal("default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' https://a.example.com https://b.example.com; font-src 'self'; connect-src 'self'; frame-src https://www.openstreetmap.org; form-action 'self'; base-uri 'self'; frame-ancestors 'none'; object-src 'none'", csp);
    }

    [Fact]
    public void A_source_with_a_vendor_or_base_url_and_no_media_hosts_allows_https_images()
    {
        Assert.Equal("'self' https:", Img(ContentSecurityPolicy.Build(Config(("Sources:roam:Vendor", "Spark")), false)));
        Assert.Equal("'self' https:", Img(ContentSecurityPolicy.Build(Config(("Sources:x:BaseUrl", "https://feed.example.com")), false)));
        Assert.Equal("'self' https://a.example.com", Img(ContentSecurityPolicy.Build(Config(("Sources:roam:Vendor", "Spark"), ("Sources:roam:MediaHosts:0", "a.example.com")), false)));
        Assert.Equal("'self'", Img(ContentSecurityPolicy.Build(Config(), false)));
    }

    [Fact]
    public void Development_adds_web_sockets_to_connect_and_nothing_else()
    {
        var prod = ContentSecurityPolicy.Build(Config(), false);
        var dev = ContentSecurityPolicy.Build(Config(), true);
        Assert.Equal(prod.Replace("connect-src 'self'", "connect-src 'self' ws: wss:"), dev);
    }

    [Theory]
    [InlineData("https://a.example.com", false)]
    [InlineData("a.example.com/path", false)]
    [InlineData("A.example.com", false)]
    [InlineData("a.example.com:8080", false)]
    [InlineData("a b", false)]
    [InlineData("*.example.com", false)]
    [InlineData("a.example.com", true)]
    [InlineData("localhost", true)]
    public void A_media_host_must_be_a_bare_lower_case_host(string host, bool good) => Assert.Equal(good, ContentSecurityPolicy.IsBareHost(host));

    [Fact]
    public void A_bad_host_is_reported_and_left_out_of_the_policy()
    {
        var config = Config(("Sources:roam:MediaHosts:0", "https://bad.example.com"), ("Sources:roam:MediaHosts:1", "good.example.com"));
        Assert.Single(ContentSecurityPolicy.Errors(config));
        Assert.Equal("'self' https://good.example.com", Img(ContentSecurityPolicy.Build(config, false)));
    }
}

public sealed class SecurityHeaderTests
{
    private static string Csp(HttpResponseMessage response) => response.Headers.GetValues("Content-Security-Policy").Single();

    [Fact]
    public async Task Every_production_answer_carries_the_exact_policy_and_the_other_headers()
    {
        using var factory = new ProductionSearchFactory();
        var tenant = factory.ClientFor();
        foreach (var path in new[] { "/", "/listing/NO-SUCH", "/no-such-page", "/healthz", "/theme.css", "/robots.txt", "/css/search.css" })
        {
            var response = await tenant.GetAsync(path);
            Assert.Equal(ProductionHttpsTests.ProductionCsp, Csp(response));
            Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.Equal("strict-origin-when-cross-origin", response.Headers.GetValues("Referrer-Policy").Single());
            Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
            Assert.Equal("camera=(), geolocation=(), microphone=(), payment=(), usb=()", response.Headers.GetValues("Permissions-Policy").Single());
            Assert.Equal("same-origin", response.Headers.GetValues("Cross-Origin-Opener-Policy").Single());
        }
        var redirect = await factory.ClientFor(https: false, remote: "8.8.8.8").GetAsync("/");
        Assert.Equal(HttpStatusCode.PermanentRedirect, redirect.StatusCode);
        Assert.Equal(ProductionHttpsTests.ProductionCsp, Csp(redirect));
        // A host with no tenant gets them too.
        Assert.Equal(ProductionHttpsTests.ProductionCsp, Csp(await factory.ClientFor("unknown.example.test").GetAsync("/")));
    }

    [Fact]
    public async Task Only_html_gains_no_transform()
    {
        using var factory = new ProductionSearchFactory();
        var client = factory.ClientFor();
        var html = (await client.GetAsync("/")).Headers.CacheControl!;
        Assert.True(html.NoCache && html.NoTransform, html.ToString());
        Assert.DoesNotContain("no-transform", (await client.GetAsync("/healthz")).Headers.CacheControl?.ToString() ?? "");
        Assert.DoesNotContain("no-transform", (await client.GetAsync("/theme.css")).Headers.CacheControl?.ToString() ?? "");
        Assert.DoesNotContain("no-transform", (await client.GetAsync("/css/search.css")).Headers.CacheControl?.ToString() ?? "");
    }

    [Fact]
    public async Task Report_mode_sends_the_report_only_header_and_off_sends_neither()
    {
        using (var report = new ProductionSearchFactory(new Dictionary<string, string?> { ["Security:CspMode"] = "report" }))
        {
            var response = await report.ClientFor().GetAsync("/healthz");
            Assert.False(response.Headers.Contains("Content-Security-Policy"));
            Assert.Equal(ProductionHttpsTests.ProductionCsp, response.Headers.GetValues("Content-Security-Policy-Report-Only").Single());
        }
        using var off = new ProductionSearchFactory(new Dictionary<string, string?> { ["Security:CspMode"] = "off" });
        var plain = await off.ClientFor().GetAsync("/healthz");
        Assert.False(plain.Headers.Contains("Content-Security-Policy"));
        Assert.False(plain.Headers.Contains("Content-Security-Policy-Report-Only"));
        Assert.Equal("nosniff", plain.Headers.GetValues("X-Content-Type-Options").Single());
    }

    [Fact]
    public async Task Development_adds_web_sockets_and_a_source_without_photo_hosts_allows_https_images()
    {
        using var dev = new SearchFactory();
        var csp = Csp(await dev.ClientFor("localhost").GetAsync("/healthz"));
        Assert.Contains("connect-src 'self' ws: wss:", csp);
        Assert.Contains("img-src 'self' https://cdn.photos.sparkplatform.com https://sparkmark-cdn.flexmls.cloud;", csp);

        using var open = new ProductionSearchFactory(new Dictionary<string, string?> { ["Sources:other:Vendor"] = "Spark" });
        Assert.Contains("img-src 'self' https:;", Csp(await open.ClientFor().GetAsync("/healthz")));
    }

    [Fact]
    public void A_media_host_that_is_not_a_bare_host_stops_start_up()
    {
        using var factory = new ProductionSearchFactory(new Dictionary<string, string?> { ["Sources:roam:MediaHosts:0"] = "https://cdn.example.com/photos" });
        var failure = factory.StartupFailure();
        Assert.NotNull(failure);
        Assert.Contains("Sources:roam:MediaHosts", failure);
    }

    [Fact]
    public async Task Hsts_lasts_30_days_by_default_and_follows_the_setting()
    {
        using (var normal = new ProductionSearchFactory())
            Assert.Equal("max-age=2592000", (await normal.ClientFor().GetAsync("/healthz")).Headers.GetValues("Strict-Transport-Security").Single());
        using var year = new ProductionSearchFactory(new Dictionary<string, string?> { ["Security:HstsDays"] = "365" });
        Assert.Equal("max-age=31536000", (await year.ClientFor().GetAsync("/healthz")).Headers.GetValues("Strict-Transport-Security").Single());
    }

    [Theory]
    [InlineData("0")]
    [InlineData("731")]
    public void An_hsts_lifetime_outside_1_to_730_days_stops_start_up(string days)
    {
        using var factory = new ProductionSearchFactory(new Dictionary<string, string?> { ["Security:HstsDays"] = days });
        Assert.Contains("Security:HstsDays", factory.StartupFailure());
    }
}

/// <summary>Every page loads only from itself and the allowed photo hosts, and has no inline script, style or handler (L16 4.8).</summary>
public class CspPageTests : IClassFixture<SearchDataFactory>
{
    private readonly SearchDataFactory _f;

    public CspPageTests(SearchDataFactory factory) => _f = factory;

    [Theory]
    [InlineData("/")]
    [InlineData("/search")]
    [InlineData("/search?city=Houma&view=grid")]
    [InlineData("/listing/FX-007")]
    [InlineData("/listing/FX-WITHHELD")]
    [InlineData("/listing/FX-REMOVED")]
    [InlineData("/inquiry/sent?listing=FX-007")]
    [InlineData("/no-such-page")]
    public async Task Pages_load_nothing_from_a_host_the_policy_does_not_allow(string path)
    {
        // The fixture's photos live on photos.example.test.
        var client = _f.ClientFor(SearchFixture.Host, new Dictionary<string, string?> { ["Sources:fixture:MediaHosts:0"] = "photos.example.test" });
        var response = await client.GetAsync(path);
        var csp = response.Headers.GetValues("Content-Security-Policy").Single();
        var allowedImages = csp.Split("; ").Single(p => p.StartsWith("img-src ")).Split(' ').Skip(1).ToList();
        var doc = new HtmlParser().ParseDocument(await response.Content.ReadAsStringAsync());

        bool SameOrigin(string? url) => url is null || !url.Contains("://") && !url.StartsWith("//");
        foreach (var img in doc.QuerySelectorAll("img"))
        {
            var src = img.GetAttribute("src");
            Assert.True(SameOrigin(src) || allowedImages.Contains("https://" + new Uri(src!).Host), $"{path}: img {src}");
        }
        foreach (var script in doc.QuerySelectorAll("script[src]")) Assert.True(SameOrigin(script.GetAttribute("src")), $"{path}: script {script.GetAttribute("src")}");
        foreach (var link in doc.QuerySelectorAll("link[rel=stylesheet], link[rel=modulepreload], link[rel=preload]")) Assert.True(SameOrigin(link.GetAttribute("href")), $"{path}: link {link.GetAttribute("href")}");
        foreach (var script in doc.QuerySelectorAll("script").Where(s => s.GetAttribute("src") is null)) Assert.Equal("application/ld+json", script.GetAttribute("type"));
        Assert.Empty(doc.QuerySelectorAll("style"));
        foreach (var element in doc.All)
        {
            Assert.Null(element.GetAttribute("style"));
            Assert.DoesNotContain(element.Attributes, a => a.Name.StartsWith("on", StringComparison.OrdinalIgnoreCase));
        }
        var allowedFrames = csp.Split("; ").Single(p => p.StartsWith("frame-src ")).Split(' ').Skip(1).ToList();
        foreach (var frame in doc.QuerySelectorAll("iframe"))
        {
            var src = frame.GetAttribute("src");
            Assert.True(src is not null && allowedFrames.Contains("https://" + new Uri(src).Host), $"{path}: iframe {src}");
        }
        Assert.Empty(doc.QuerySelectorAll("object, embed, form[action^='http']"));
    }
}
