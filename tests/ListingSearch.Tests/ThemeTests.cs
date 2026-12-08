using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using AngleSharp.Html.Parser;

namespace ListingSearch.Tests;

public class ThemeTests(SearchFactory factory) : IClassFixture<SearchFactory>
{
    private static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    [Fact]
    public async Task The_first_tenants_theme_has_exactly_the_documented_values_fonts_and_stacks()
    {
        var css = await factory.CreateClient().GetStringAsync("/theme.css");
        foreach (var line in new[]
        {
            "--bg: #F8F5EF;", "--text: #292929;", "--primary: #000000;", "--header-bg: #000000;", "--footer-bg: #000000;",
            "--surface-alt: #D6CEC3;", "--heading: #171717;", "--muted: #57534E;", "--border: #807970;", "--on-header: #F8F5EF;"
        })
            Assert.Contains(line, css);
        Assert.Equal(2, Regex.Matches(css, "@font-face").Count);
        Assert.Contains("font-family: 'Cormorant Garamond'", css);
        Assert.Contains("url('/fonts/cormorant-garamond.woff2')", css);
        Assert.Contains("font-family: 'DM Sans'", css);
        Assert.Contains("url('/fonts/dm-sans.woff2')", css);
        Assert.Contains("--font-heading: 'Cormorant Garamond', Georgia, serif;", css);
        Assert.Contains("--font-body: 'DM Sans', Arial, sans-serif;", css);
    }

    [Fact]
    public async Task The_demo_theme_has_its_colours_derived_values_system_stacks_and_no_font_face()
    {
        var css = await factory.CreateClient().GetStringAsync("/theme.css?account=demo");
        Assert.Contains("--bg: #FFFFFF;", css);
        Assert.Contains("--text: #1F2933;", css);
        Assert.Contains("--primary: #0B5CAD;", css);
        Assert.Contains("--header-bg: #0B5CAD;", css);
        Assert.Contains("--footer-bg: #1F2933;", css);
        Assert.Contains("--heading: #1F2933;", css);   // derived: heading = text
        Assert.Contains("--surface-alt: #", css);
        Assert.DoesNotContain("@font-face", css);
        Assert.Contains("--font-heading: Georgia, 'Times New Roman', serif;", css);
        Assert.Contains("--font-body: system-ui", css);
    }

    [Fact]
    public async Task The_two_tenants_get_different_bodies_and_a_theme_with_the_current_version_is_immutable()
    {
        var client = factory.CreateClient();
        var first = await client.GetAsync("/theme.css");
        var second = await client.GetAsync("/theme.css?account=demo");
        Assert.NotEqual(await first.Content.ReadAsStringAsync(), await second.Content.ReadAsStringAsync());
        Assert.Equal("text/css", first.Content.Headers.ContentType?.MediaType);

        // The page links the theme with its current version; requesting exactly that link is immutable.
        var doc = new HtmlParser().ParseDocument(await client.GetStringAsync("/"));
        var href = doc.QuerySelector("link[rel=stylesheet][href^='/theme.css']")!.GetAttribute("href")!;
        Assert.Matches(@"^/theme\.css\?v=[0-9a-f]{16}$", href);
        var current = await client.GetAsync(href);
        Assert.Contains("immutable", current.Headers.CacheControl!.ToString());
        Assert.Contains("max-age=31536000", current.Headers.CacheControl.ToString());

        foreach (var stale in new[] { "/theme.css", "/theme.css?v=0000000000000000", "/theme.css?v=" })
        {
            var response = await client.GetAsync(stale);
            Assert.True(response.Headers.CacheControl!.NoCache, stale);
            Assert.DoesNotContain("immutable", response.Headers.CacheControl.ToString());
        }
    }

    [Fact]
    public async Task A_themed_page_links_search_css_then_the_theme_and_the_link_carries_the_key_when_resolved_by_query()
    {
        var doc = new HtmlParser().ParseDocument(await factory.CreateClient().GetStringAsync("/?account=demo"));
        var sheets = doc.QuerySelectorAll("head link[rel=stylesheet]").Select(l => l.GetAttribute("href")!).ToList();
        Assert.Equal(2, sheets.Count);
        Assert.Contains("search", sheets[0]);
        Assert.StartsWith("/theme.css?v=", sheets[1]);
        Assert.EndsWith("&account=demo", sheets[1]);
        Assert.Empty(doc.QuerySelectorAll("style"));
    }

    [Fact]
    public async Task Theme_css_is_tenant_resolved_so_an_unknown_host_gets_the_plain_404()
    {
        var response = await factory.ClientFor("nobody.test", SearchFactory.Deployed()).GetAsync("/theme.css");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("Not found", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task The_platform_page_is_unthemed_but_still_loads_the_platform_stylesheet()
    {
        var client = factory.ClientFor("platform.test", SearchFactory.Deployed("platform.test"));
        var doc = new HtmlParser().ParseDocument(await client.GetStringAsync("/"));
        var sheets = doc.QuerySelectorAll("head link[rel=stylesheet]").Select(l => l.GetAttribute("href")!).ToList();
        Assert.Single(sheets);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(sheets[0])).StatusCode);   // the fingerprinted asset URL is not tenant-resolved
    }

    [Fact]
    public void The_two_font_files_are_the_approved_ones()
    {
        var fonts = Path.Combine(RepoRoot.Path, "src", "ListingSearch.Web", "wwwroot", "fonts");
        Assert.Equal("d80df8ff5aecd299a61549f9e29ab1ed0b9b05f4ea71d50fe978e07d5240b235", Sha256(File.ReadAllBytes(Path.Combine(fonts, "cormorant-garamond.woff2"))));
        Assert.Equal("9fea608a947e67020c33cad9a6fe3d60c54119dfb8cff87768a8117a15ed7543", Sha256(File.ReadAllBytes(Path.Combine(fonts, "dm-sans.woff2"))));
        Assert.True(File.Exists(Path.Combine(fonts, "OFL-CormorantGaramond.txt")));
        Assert.True(File.Exists(Path.Combine(fonts, "OFL-DMSans.txt")));
        Assert.False(File.Exists(Path.Combine(fonts, "cormorant-garamond-italic.woff2")));
    }
}
