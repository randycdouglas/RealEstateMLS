using System.Net;
using AngleSharp.Html.Parser;
using ListingSearch.Web.Common;
using ListingSearch.Web.Data;
using ListingSearch.Web.Tenancy;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace ListingSearch.Tests;

/// <summary>The four-condition indexing policy as a pure function (LS 8.1).</summary>
public class IndexingPolicyTests
{
    private static TenantInfo Tenant(bool sample) =>
        new(1, "t", "T", TenantStatus.Active, "", null, null, null, null, null, null, null, null, null, new BrandInput("#FFFFFF", "#000000", "#000000", "#000000", "#000000"), null, null, sample);

    private static TenantContext Primary(bool sample = false) => new(Tenant(sample), Resolution.Domain, "https://real.test", false, false);

    private static IndexingPolicy Policy(string environment, bool launch) =>
        new(new FakeEnvironment(environment), new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Indexing:LaunchApproved"] = launch ? "true" : "false" }).Build());

    [Fact]
    public void All_four_conditions_make_a_response_indexable() => Assert.True(Policy("Production", true).IsIndexable(Primary(), "real.test"));

    [Fact]
    public void The_host_comparison_ignores_case() => Assert.True(Policy("Production", true).IsIndexable(Primary(), "REAL.test"));

    [Theory]
    [InlineData("Development", true)]
    [InlineData("Staging", true)]
    [InlineData("Production", false)]
    public void Environment_and_the_launch_switch_each_close_the_door(string environment, bool launch) =>
        Assert.False(Policy(environment, launch).IsIndexable(Primary(), "real.test"));

    [Fact]
    public void A_sample_source_closes_the_door_even_with_the_switch_on() => Assert.False(Policy("Production", true).IsIndexable(Primary(sample: true), "real.test"));

    [Fact]
    public void Only_the_primary_host_is_indexable()
    {
        var policy = Policy("Production", true);
        Assert.False(policy.IsIndexable(Primary(), "second.test"));
        Assert.False(policy.IsIndexable(Primary(), "site000000.siteasp.net"));
        Assert.False(policy.IsIndexable(Primary(), null));
        Assert.False(policy.IsIndexable(new TenantContext(Tenant(false), Resolution.Query, "https://real.test", false, false), "real.test"));
        Assert.False(policy.IsIndexable(new TenantContext(Tenant(false), Resolution.Query, "https://platform.test", true, false), "platform.test"));
        Assert.False(policy.IsIndexable(TenantContext.None, "real.test"));
        Assert.False(policy.IsIndexable((TenantContext?)null, "real.test"));
    }

    private sealed class FakeEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "x";
        public string ContentRootPath { get; set; } = "";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}

/// <summary>Headers, meta and robots.txt in Production (D1 acceptance, Indexing).</summary>
public sealed class ProductionIndexingTests : IAsyncLifetime
{
    private readonly ProductionSearchFactory _factory = new();

    public async Task InitializeAsync() => await _factory.SyncAsync();

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    private static string RobotsLines(string body) => body.Replace("\r\n", "\n");

    [Theory]
    [InlineData("/")]
    [InlineData("/search")]
    [InlineData("/listing/SAMPLE-100000")]
    [InlineData("/no-such-page")]
    [InlineData("/sample/house-01-a.svg")]
    [InlineData("/healthz")]
    [InlineData("/robots.txt")]
    public async Task Unlaunched_every_response_carries_noindex(string path)
    {
        var response = await _factory.ClientFor().GetAsync(path);
        Assert.Equal("noindex, nofollow", string.Join(",", response.Headers.GetValues("X-Robots-Tag")));
    }

    [Fact]
    public async Task Unlaunched_theme_css_and_redirects_carry_noindex_too()
    {
        var home = new HtmlParser().ParseDocument(await _factory.ClientFor().GetStringAsync("/"));
        var theme = await _factory.ClientFor().GetAsync(home.QuerySelector("link[href^='/theme.css']")!.GetAttribute("href")!);
        Assert.Equal("noindex, nofollow", string.Join(",", theme.Headers.GetValues("X-Robots-Tag")));
        var redirect = await _factory.ClientFor(https: false, remote: "8.8.8.8").GetAsync("/");
        Assert.Equal(HttpStatusCode.PermanentRedirect, redirect.StatusCode);
        Assert.Equal("noindex, nofollow", string.Join(",", redirect.Headers.GetValues("X-Robots-Tag")));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/search")]
    [InlineData("/listing/SAMPLE-100000")]
    [InlineData("/no-such-page")]
    public async Task Unlaunched_each_page_has_exactly_one_robots_meta(string path)
    {
        var doc = new HtmlParser().ParseDocument(await (await _factory.ClientFor().GetAsync(path)).Content.ReadAsStringAsync());
        var meta = Assert.Single(doc.QuerySelectorAll("meta[name=robots]"));
        Assert.Equal("noindex, nofollow", meta.GetAttribute("content"));
    }

    [Fact]
    public async Task Unlaunched_robots_txt_disallows_everything()
    {
        var body = await _factory.ClientFor().GetStringAsync("/robots.txt");
        Assert.Equal("User-agent: *\nDisallow: /\n", RobotsLines(body));
    }

    [Fact]
    public async Task Launch_approved_on_a_sample_tenant_changes_nothing()
    {
        using var launched = new ProductionSearchFactory(new Dictionary<string, string?> { ["Indexing:LaunchApproved"] = "true" }, existingDatabase: _factory.DatabaseName,
            keyPath: _factory.KeyPath, mediaPath: _factory.MediaPath);
        var client = launched.ClientFor();
        var response = await client.GetAsync("/search");
        Assert.Equal("noindex, nofollow", string.Join(",", response.Headers.GetValues("X-Robots-Tag")));
        Assert.Single(new HtmlParser().ParseDocument(await response.Content.ReadAsStringAsync()).QuerySelectorAll("meta[name=robots]"));
        Assert.Equal("User-agent: *\nDisallow: /\n", RobotsLines(await client.GetStringAsync("/robots.txt")));
    }

    [Fact]
    public async Task Launch_approved_opens_only_a_real_tenants_primary_host()
    {
        using var launched = new ProductionSearchFactory(new Dictionary<string, string?> { ["Indexing:LaunchApproved"] = "true", ["Tenancy:PlatformHosts:0"] = "platform.real.test", ["Admin:Hosts:0"] = "admin.real.test" },
            existingDatabase: _factory.DatabaseName, keyPath: _factory.KeyPath, mediaPath: _factory.MediaPath);
        await launched.WithDbAsync(async db =>
        {
            var source = new ListingSource { Code = "real-feed", Name = "Real MLS", ProviderKind = ListingProviderKind.Sample, Enabled = true, DisplayableStatuses = "Active", LastSuccessfulSyncUtc = DateTime.UtcNow };
            var tenant = new Tenant { Key = "real", Name = "Real Realty", Status = TenantStatus.Active };
            tenant.Domains.Add(new TenantDomain { Host = "real.test", IsPrimary = true });
            tenant.Domains.Add(new TenantDomain { Host = "second.real.test", IsPrimary = false });
            db.Tenants.Add(tenant);
            db.ListingSources.Add(source);
            await db.SaveChangesAsync();
            db.TenantSources.Add(new TenantSource { TenantId = tenant.Id, SourceId = source.Id });
            await db.SaveChangesAsync();
            return 0;
        });

        var primary = launched.ClientFor("real.test");
        var search = await primary.GetAsync("/search");
        Assert.Equal(HttpStatusCode.OK, search.StatusCode);
        Assert.False(search.Headers.Contains("X-Robots-Tag"));
        Assert.Empty(new HtmlParser().ParseDocument(await search.Content.ReadAsStringAsync()).QuerySelectorAll("meta[name=robots]"));
        var robots = RobotsLines(await primary.GetStringAsync("/robots.txt"));
        Assert.Equal("User-agent: *\nDisallow: /admin\nDisallow: /account\nDisallow: /internal\nDisallow: /api/\nDisallow: /my/\nDisallow: /inquiry/\nSitemap: https://real.test/sitemap.xml\n", robots);

        foreach (var (host, path) in new[] { ("second.real.test", "/search"), ("platform.real.test", "/search?account=real"), ("admin.real.test", "/robots.txt") })
        {
            var response = await launched.ClientFor(host).GetAsync(path);
            Assert.Equal("noindex, nofollow", string.Join(",", response.Headers.GetValues("X-Robots-Tag")));
        }
        Assert.Equal("User-agent: *\nDisallow: /\n", RobotsLines(await launched.ClientFor("admin.real.test").GetStringAsync("/robots.txt")));
        Assert.Equal("User-agent: *\nDisallow: /\n", RobotsLines(await launched.ClientFor("second.real.test").GetStringAsync("/robots.txt")));
    }

    [Fact]
    public async Task Development_with_the_switch_on_is_not_indexable()
    {
        using var dev = new SearchFactory();
        var client = dev.ClientFor("localhost", new Dictionary<string, string?> { ["Indexing:LaunchApproved"] = "true" });
        var response = await client.GetAsync("/search");
        Assert.Equal("noindex, nofollow", string.Join(",", response.Headers.GetValues("X-Robots-Tag")));
        Assert.Equal("User-agent: *\nDisallow: /\n", RobotsLines(await client.GetStringAsync("/robots.txt")));
    }
}
