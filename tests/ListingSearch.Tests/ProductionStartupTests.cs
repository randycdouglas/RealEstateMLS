using System.Net;
using AngleSharp.Html.Parser;
using ListingSearch.Web.Data;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ListingSearch.Tests;

/// <summary>Production start-up, seeding and the six start-up checks (D1.1, D1.3).</summary>
public sealed class ProductionStartupTests : IAsyncLifetime
{
    private readonly ProductionSearchFactory _factory = new();
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        _client = _factory.ClientFor();
        await _factory.SyncAsync(_client);
    }

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task The_tenant_home_is_200_with_the_brokerage_header_logo_and_sample_listings_under_the_banner()
    {
        var response = await _client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var doc = new HtmlParser().ParseDocument(await response.Content.ReadAsStringAsync());
        Assert.Equal("Beautiful Day Realty", doc.QuerySelector(".site-header img.brand-logo")?.GetAttribute("alt"));

        var search = new HtmlParser().ParseDocument(await _client.GetStringAsync("/search"));
        Assert.NotEmpty(search.QuerySelectorAll(".listing-card"));
        Assert.NotNull(search.QuerySelector(".sample-banner"));
    }

    [Fact]
    public async Task Search_detail_theme_logo_and_a_sample_svg_all_answer_200()
    {
        var home = new HtmlParser().ParseDocument(await _client.GetStringAsync("/"));
        var logo = home.QuerySelector("img.brand-logo")!.GetAttribute("src")!;
        Assert.StartsWith("/media/", logo);
        var theme = home.QuerySelector("link[href^='/theme.css']")!.GetAttribute("href")!;
        // Sample listing numbers move with the calendar (SampleData), so take a real one from the results.
        var search = new HtmlParser().ParseDocument(await _client.GetStringAsync("/search"));
        var detail = search.QuerySelector("a[href^='/listing/']")!.GetAttribute("href")!;
        foreach (var url in new[] { "/search", detail, theme, logo, "/sample/house-01-a.svg" })
            Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task The_database_holds_one_tenant_one_primary_domain_one_source_and_no_demo()
    {
        var (tenants, domains, primary, sources, demo) = await _factory.WithDbAsync(async db => (
            await db.Tenants.CountAsync(), await db.TenantDomains.CountAsync(), await db.TenantDomains.CountAsync(d => d.IsPrimary && d.Host == ProductionSearchFactory.TenantHost),
            await db.ListingSources.CountAsync(), await db.Tenants.CountAsync(t => t.Key == "demo")));
        Assert.Equal((1, 1, 1, 2, 0), (tenants, domains, primary, sources, demo));   // two sources: the sample one and the disabled roam one (L17)
    }

    [Fact]
    public async Task Running_the_seed_again_changes_nothing()
    {
        Task<string> Snapshot() => _factory.WithDbAsync(async db =>
            string.Join("|", await db.Tenants.CountAsync(), await db.TenantDomains.CountAsync(), await db.MediaFiles.CountAsync(), await db.SeedSets.CountAsync(),
                await db.TenantSources.CountAsync(), await db.ListingSources.CountAsync()));
        var before = await Snapshot();
        await _factory.Services.GetRequiredService<Seeder>().RunAsync();
        Assert.Equal(before, await Snapshot());
    }

    [Fact]
    public async Task An_edited_tenant_value_survives_a_restart()
    {
        await _factory.WithDbAsync(async db =>
        {
            var tenant = await db.Tenants.SingleAsync();
            tenant.Name = "Edited Name Realty";
            await db.SaveChangesAsync();
            return 0;
        });
        using var second = new ProductionSearchFactory(existingDatabase: _factory.DatabaseName, keyPath: _factory.KeyPath, mediaPath: _factory.MediaPath);
        var name = await second.WithDbAsync(db => db.Tenants.Select(t => t.Name).SingleAsync());
        Assert.Equal("Edited Name Realty", name);
        Assert.Equal(1, await second.WithDbAsync(db => db.TenantDomains.CountAsync()));
    }

    [Fact]
    public async Task A_second_host_on_the_same_key_folder_reads_an_antiforgery_token_the_first_issued()
    {
        // Host one issues a token (creating the key); host two, started afterwards on the same folder, validates it.
        var one = _factory.Services.GetRequiredService<IAntiforgery>();
        var issue = new DefaultHttpContext { RequestServices = _factory.Services };
        issue.Request.Scheme = "https";
        var tokens = one.GetAndStoreTokens(issue);
        var cookie = issue.Response.Headers.SetCookie.ToString().Split(';')[0];
        Assert.False(string.IsNullOrEmpty(tokens.RequestToken));

        using var second = new ProductionSearchFactory(existingDatabase: _factory.DatabaseName, keyPath: _factory.KeyPath, mediaPath: _factory.MediaPath);
        var check = new DefaultHttpContext { RequestServices = second.Services };
        check.Request.Scheme = "https";
        check.Request.Method = "POST";
        check.Request.Headers.Cookie = cookie;
        check.Request.Headers[tokens.HeaderName!] = tokens.RequestToken;
        Assert.True(await second.Services.GetRequiredService<IAntiforgery>().IsRequestValidAsync(check));
    }
}

/// <summary>Faults that must stop a Production start, each naming the key (D1.3 checks 1 to 6).</summary>
public class ProductionStartupCheckTests
{
    private static string Fail(IDictionary<string, string?>? overrides = null, string? migrateTo = null, bool prepareDatabase = true, string? keyPath = null, string? mediaPath = null)
    {
        using var factory = new ProductionSearchFactory(overrides, migrateTo: migrateTo, prepareDatabase: prepareDatabase, keyPath: keyPath, mediaPath: mediaPath);
        var message = factory.StartupFailure();
        Assert.NotNull(message);
        Assert.StartsWith("Startup checks failed:", message);
        return message;
    }

    [Fact]
    public void A_database_with_a_pending_migration_stops_the_start_and_names_it()
    {
        var message = Fail(migrateTo: "20261208201509_InitialTenancy");
        Assert.Contains("20261208202512_TenantBrandingAndMedia", message);
        Assert.Contains("schema.sql", message);
        Assert.DoesNotContain("Server=", message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Trusted_Connection", message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_database_that_does_not_answer_stops_the_start_without_leaking_the_connection_string()
    {
        var message = Fail(prepareDatabase: false);
        Assert.Contains("database does not answer", message);
        Assert.DoesNotContain("Server=", message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Trusted_Connection", message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ListingSearch_t_", message);
    }

    [Theory]
    [InlineData("ConnectionStrings:Default", "", "ConnectionStrings:Default")]
    [InlineData("ConnectionStrings:Default", "Server=x;Password=REPLACE_ME", "ConnectionStrings:Default")]
    [InlineData("ConnectionStrings:Default", "Server=(localdb)\\MSSQLLocalDB;Database=x", "ConnectionStrings:Default")]
    [InlineData("Admin:Hosts:0", "", "Admin:Hosts")]
    [InlineData("Admin:Hosts:0", "https://search-admin.example.com", "Admin:Hosts")]
    [InlineData("Admin:Hosts:0", "Search-Admin.example.com", "Admin:Hosts")]
    [InlineData("Admin:Hosts:0", "admin.example.com:8080", "Admin:Hosts")]
    [InlineData("Tenancy:PlatformHosts:0", "bad host.example.com", "Tenancy:PlatformHosts")]
    [InlineData("Seed:TenantDomains:beautifulday:0", "search.example.com/path", "Seed:TenantDomains:beautifulday")]
    [InlineData("Tenancy:PlatformHosts:0", ProductionSearchFactory.TenantHost, "Tenancy:PlatformHosts")]
    [InlineData("Tenancy:AllowAccountQuery", "true", "Tenancy:AllowAccountQuery")]
    [InlineData("Tenancy:DefaultAccountKey", "beautifulday", "Tenancy:DefaultAccountKey")]
    [InlineData("DataProtection:KeyPath", "", "DataProtection:KeyPath")]
    [InlineData("Media:Path", "", "Media:Path")]
    [InlineData("ForwardedHeaders:KnownNetworks:0", "not-a-network", "ForwardedHeaders:KnownNetworks")]
    [InlineData("ForwardedHeaders:KnownProxies:0", "not-an-address", "ForwardedHeaders:KnownProxies")]
    public void One_fault_stops_the_start_and_names_the_key(string key, string value, string expected)
    {
        var message = Fail(new Dictionary<string, string?> { [key] = value });
        Assert.Contains(expected, message);
    }

    [Fact]
    public void A_connection_string_with_a_placeholder_password_is_not_echoed()
    {
        var message = Fail(new Dictionary<string, string?> { ["ConnectionStrings:Default"] = "Server=db.example;Password=REPLACE_secretvalue" });
        Assert.DoesNotContain("secretvalue", message);
        Assert.DoesNotContain("db.example", message);
    }

    [Fact]
    public void Two_faults_are_both_listed()
    {
        var message = Fail(new Dictionary<string, string?> { ["Tenancy:AllowAccountQuery"] = "true", ["Admin:Hosts:0"] = "" });
        Assert.Contains("Tenancy:AllowAccountQuery", message);
        Assert.Contains("Admin:Hosts", message);
    }

    [Fact]
    public void Key_and_media_folders_must_differ_and_stay_out_of_the_web_root()
    {
        var shared = Path.Combine(Path.GetTempPath(), "ls-same-" + Guid.NewGuid().ToString("N"));
        try
        {
            Assert.Contains("two different folders", Fail(keyPath: shared, mediaPath: shared));
            var webRoot = Path.Combine(RepoRoot.Path, "src", "ListingSearch.Web", "wwwroot", "ls-test-" + Guid.NewGuid().ToString("N"));
            Assert.Contains("DataProtection:KeyPath must not be inside the web root", Fail(keyPath: webRoot, mediaPath: shared + "-m"));
            Assert.False(Directory.Exists(webRoot));
        }
        finally
        {
            foreach (var folder in new[] { shared, shared + "-m" }) if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void A_key_or_media_folder_that_does_not_exist_is_created()
    {
        using var factory = new ProductionSearchFactory();
        Assert.False(Directory.Exists(factory.KeyPath));
        Assert.False(Directory.Exists(factory.MediaPath));
        Assert.Null(factory.StartupFailure());
        Assert.True(Directory.Exists(factory.KeyPath));
        Assert.True(Directory.Exists(factory.MediaPath));
    }
}
