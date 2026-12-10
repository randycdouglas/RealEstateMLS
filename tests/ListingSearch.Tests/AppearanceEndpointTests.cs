using System.Net;
using System.Text;
using System.Text.Json;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace ListingSearch.Tests;

/// <summary><c>/internal/tenants/{key}/appearance</c> (B2): the theme key the brokerage site sends, and what the search site renders after it.</summary>
public sealed class AppearanceEndpointTests : IClassFixture<SearchFactory>, IAsyncLifetime
{
    private const string SettingsToken = "test-settings-token-0123456789-abcdefghijk";
    private readonly SearchFactory _factory;

    public AppearanceEndpointTests(SearchFactory factory) => _factory = factory;

    public async Task InitializeAsync() => await Post("beautifulday", "{\"theme\":\"classic\"}", SettingsToken);
    public Task DisposeAsync() => Task.CompletedTask;

    private HttpClient Client() => _factory.ClientFor("localhost", new Dictionary<string, string?> { ["Internal:SettingsToken"] = SettingsToken });

    private static HttpRequestMessage Req(HttpMethod method, string key, string? token, string? body = null)
    {
        var request = new HttpRequestMessage(method, $"/internal/tenants/{key}/appearance");
        if (token is not null) request.Headers.Add("X-Internal-Token", token);
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        return request;
    }

    private Task<HttpResponseMessage> Post(string key, string? body, string? token) => Client().SendAsync(Req(HttpMethod.Post, key, token, body));
    private static async Task<JsonDocument> Json(HttpResponseMessage r) => JsonDocument.Parse(await r.Content.ReadAsStringAsync());
    private async Task<string> ThemeCss() => await _factory.CreateClient().GetStringAsync("/theme.css");
    private async Task<IDocument> Page() => new HtmlParser().ParseDocument(await _factory.CreateClient().GetStringAsync("/"));

    [Fact]
    public async Task Without_a_right_token_it_is_the_ordinary_404()
    {
        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Post })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await Client().SendAsync(Req(method, "beautifulday", null, "{\"theme\":\"signature\"}"))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await Client().SendAsync(Req(method, "beautifulday", SettingsToken + "x", "{\"theme\":\"signature\"}"))).StatusCode);
        }
    }

    [Fact]
    public async Task Both_the_settings_token_and_the_job_token_work_and_an_unknown_tenant_is_404()
    {
        Assert.Equal(HttpStatusCode.OK, (await Post("beautifulday", "{\"theme\":\"classic\"}", SettingsToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Post("beautifulday", "{\"theme\":\"classic\"}", SearchFactory.TestToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Post("nobody", "{\"theme\":\"classic\"}", SettingsToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Client().SendAsync(Req(HttpMethod.Get, "nobody", SettingsToken))).StatusCode);
    }

    [Theory]
    [InlineData("beautifulday", "{\"theme\":\"nope\"}")]
    [InlineData("beautifulday", "{\"theme\":\"Sig nature\"}")]
    [InlineData("beautifulday", "{\"theme\":\"\"}")]
    [InlineData("beautifulday", "{\"theme\":5}")]
    [InlineData("beautifulday", "{}")]
    [InlineData("beautifulday", "[]")]
    [InlineData("beautifulday", "not json")]
    [InlineData("demo", "{\"theme\":\"signature\"}")]
    public async Task A_malformed_or_unknown_theme_is_a_400_with_a_plain_message_and_changes_nothing(string key, string body)
    {
        var response = await Post(key, body, SettingsToken);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var doc = await Json(response);
        Assert.StartsWith("The search site does not have a look called '", doc.RootElement.GetProperty("error").GetString());
        Assert.DoesNotContain("--rule:", await ThemeCss());
    }

    [Fact]
    public async Task A_51_character_theme_and_an_oversized_body_are_refused()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await Post("beautifulday", "{\"theme\":\"" + new string('a', 51) + "\"}", SettingsToken)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post("beautifulday", "{\"theme\":\"signature\",\"pad\":\"" + new string('x', 9000) + "\"}", SettingsToken)).StatusCode);
    }

    [Fact]
    public async Task Signature_is_stored_trimmed_and_lower_cased_idempotent_and_reported_by_get_with_no_store()
    {
        var first = await Post("beautifulday", "{\"theme\":\"  Signature \"}", SettingsToken);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Contains("no-store", first.Headers.CacheControl!.ToString());
        using (var doc = await Json(first))
        {
            Assert.Equal("beautifulday", doc.RootElement.GetProperty("tenant").GetString());
            Assert.Equal("signature", doc.RootElement.GetProperty("theme").GetString());
            Assert.Equal(["classic", "signature"], doc.RootElement.GetProperty("known").EnumerateArray().Select(e => e.GetString()!).ToArray());
        }
        var cssAfterFirst = await ThemeCss();
        Assert.Equal(HttpStatusCode.OK, (await Post("beautifulday", "{\"theme\":\"signature\"}", SettingsToken)).StatusCode);
        Assert.Equal(cssAfterFirst, await ThemeCss());

        var get = await Client().SendAsync(Req(HttpMethod.Get, "beautifulday", SettingsToken));
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.Contains("no-store", get.Headers.CacheControl!.ToString());
        using var got = await Json(get);
        Assert.Equal("signature", got.RootElement.GetProperty("theme").GetString());
    }

    [Fact]
    public async Task The_demo_tenant_knows_only_classic()
    {
        var response = await Post("demo", "{\"theme\":\"classic\"}", SettingsToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = await Json(response);
        Assert.Equal(["classic"], doc.RootElement.GetProperty("known").EnumerateArray().Select(e => e.GetString()!).ToArray());
    }

    [Fact]
    public async Task After_signature_the_theme_css_the_logos_and_the_icons_change_and_after_classic_everything_is_back_byte_for_byte()
    {
        var classicCss = await ThemeCss();
        var classicHeader = (await Page()).QuerySelector(".site-header img")!.GetAttribute("src");
        Assert.StartsWith("/media/", classicHeader);
        Assert.DoesNotContain("--rule:", classicCss);

        await Post("beautifulday", "{\"theme\":\"signature\"}", SettingsToken);
        var css = await ThemeCss();
        foreach (var line in new[]
        {
            "--bg: #FFFFFF;", "--text: #292D2B;", "--primary: #203E36;", "--header-bg: #FAF7EF;", "--footer-bg: #172F29;", "--surface-alt: #FFFFFF;", "--border: #767064;",
            "--font-heading: 'Playfair Display', Georgia, 'Times New Roman', serif;", "--font-body: 'DM Sans', Arial, sans-serif;",
            "--rule: #DDD6C8;", "--footer-accent: #E1C48D;", "--radius-sm: 0;", "--radius-md: 0;", "--heading-weight: 400;", "--heading-tracking: -.03em;", "--logo-scale: 1.3;",
            "--footer-logo-offset: 0;", "url('/fonts/playfair-display.woff2')"
        })
            Assert.Contains(line, css);
        Assert.NotEqual(classicCss, css);

        var doc = await Page();
        var header = Assert.Single(doc.QuerySelectorAll(".site-header img"));
        var footer = Assert.Single(doc.QuerySelectorAll(".site-footer img"));
        Assert.Equal("/brand/beautifulday/signature/logo-light-440.webp", header.GetAttribute("src"));
        Assert.Equal("/brand/beautifulday/signature/logo-dark-440.webp", footer.GetAttribute("src"));
        Assert.Equal(("440", "221", "Beautiful Day Realty"), (header.GetAttribute("width"), header.GetAttribute("height"), header.GetAttribute("alt")));
        Assert.Equal("Beautiful Day Realty", footer.GetAttribute("alt"));
        Assert.Equal("/brand/beautifulday/signature/favicon.ico", doc.QuerySelector("link[rel=icon]")!.GetAttribute("href"));
        Assert.Equal("/brand/beautifulday/signature/apple-touch-icon.png", doc.QuerySelector("link[rel=apple-touch-icon]")!.GetAttribute("href"));
        Assert.Contains(ThemeVersion(css), doc.QuerySelector("link[href^='/theme.css']")!.GetAttribute("href"));
        Assert.NotNull(doc.QuerySelector(".compliance-footer"));

        var client = _factory.CreateClient();
        foreach (var path in new[] { "logo-light-440.webp", "logo-dark-440.webp", "favicon.ico", "apple-touch-icon.png" })
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/brand/beautifulday/signature/" + path)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/fonts/playfair-display.woff2")).StatusCode);

        await Post("beautifulday", "{\"theme\":\"classic\"}", SettingsToken);
        Assert.Equal(classicCss, await ThemeCss());
        var back = await Page();
        Assert.Equal(classicHeader, back.QuerySelector(".site-header img")!.GetAttribute("src"));
        Assert.Equal("/favicon.ico", back.QuerySelector("link[rel=icon]")!.GetAttribute("href"));
    }

    private static string ThemeVersion(string css) => ListingSearch.Web.Common.ThemeCss.Build(new("#FFFFFF", "#292D2B", "#203E36", "#FAF7EF", "#172F29", "#FFFFFF", null, null, "#767064"), "playfair-dm-sans", null, null,
        ListingSearch.Web.Common.TenantThemes.Find("beautifulday", "signature")!.Shape).Version;

    [Fact]
    public async Task The_diagnostics_report_the_look_per_tenant()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Internal-Token", SearchFactory.TestToken);
        Assert.Contains("appearance beautifulday: classic", await client.GetStringAsync("/internal/diag"));
        await Post("beautifulday", "{\"theme\":\"signature\"}", SettingsToken);
        Assert.Contains("appearance beautifulday: signature", await client.GetStringAsync("/internal/diag"));
    }
}
