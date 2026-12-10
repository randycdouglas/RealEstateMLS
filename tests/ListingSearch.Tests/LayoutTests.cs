using System.Net;
using System.Security.Cryptography;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using ListingSearch.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace ListingSearch.Tests;

public class LayoutTests(SearchFactory factory) : IClassFixture<SearchFactory>
{
    private static IDocument Parse(string html) => new HtmlParser().ParseDocument(html);
    private static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private async Task<IDocument> Page(string url = "/") => Parse(await factory.CreateClient().GetStringAsync(url));

    [Fact]
    public async Task The_first_tenants_header_has_one_logo_image_inside_a_link_to_the_search_home()
    {
        var doc = await Page();
        var images = doc.QuerySelectorAll(".site-header img");
        var img = Assert.Single(images);
        Assert.Matches(@"^/media/[0-9a-f]{32}\.webp$", img.GetAttribute("src"));
        Assert.Equal("Beautiful Day Realty", img.GetAttribute("alt"));
        Assert.Equal("2000", img.GetAttribute("width"));
        Assert.Equal("990", img.GetAttribute("height"));
        var link = img.ParentElement!;
        Assert.Equal("a", link.LocalName.ToLowerInvariant());
        Assert.Equal("/", link.GetAttribute("href"));
        Assert.Empty(doc.QuerySelectorAll(".site-header .brand-name"));
    }

    [Fact]
    public async Task The_first_tenants_footer_repeats_the_logo_rule_and_the_name_is_present_on_the_page()
    {
        var doc = await Page();
        var img = Assert.Single(doc.QuerySelectorAll(".site-footer img"));
        Assert.Equal(doc.QuerySelector(".site-header img")!.GetAttribute("src"), img.GetAttribute("src"));
        Assert.Equal("Beautiful Day Realty", img.GetAttribute("alt"));
        Assert.Equal("2000", img.GetAttribute("width"));
    }

    [Fact]
    public async Task The_demo_tenant_shows_its_name_as_text_with_no_image_in_header_or_footer()
    {
        var doc = await Page("/?account=demo");
        Assert.Empty(doc.QuerySelectorAll("img"));
        Assert.Equal("Demo Realty", doc.QuerySelector(".site-header .brand")!.TextContent);
        Assert.Equal("Demo Realty", doc.QuerySelector(".site-footer__name")!.TextContent);
    }

    [Fact]
    public async Task The_parent_site_link_is_shown_for_the_first_tenant_and_not_for_demo()
    {
        var link = (await Page()).QuerySelector(".site-header .site-nav__link--parent");
        Assert.Equal("Beautiful Day Realty Home", link!.TextContent);
        Assert.Equal("https://www.beautifuldayrealty.com", link.GetAttribute("href"));
        Assert.Null((await Page("/?account=demo")).QuerySelector(".site-nav__link--parent"));
    }

    [Fact]
    public async Task The_header_has_a_search_link_a_skip_link_and_at_most_three_items()
    {
        var doc = await Page();
        Assert.Equal("#main", doc.QuerySelector("a.skip-link")!.GetAttribute("href"));
        Assert.NotNull(doc.QuerySelector("main#main"));
        var items = doc.QuerySelectorAll(".site-nav__list li").ToList();
        Assert.InRange(items.Count, 1, 3);
        Assert.Equal("Search", items[0].TextContent);
    }

    [Fact]
    public async Task The_branded_not_found_page_keeps_the_header_and_footer()
    {
        var response = await factory.CreateClient().GetAsync("/nothing-here");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var doc = Parse(await response.Content.ReadAsStringAsync());
        Assert.NotNull(doc.QuerySelector(".site-header img"));
        Assert.Equal("Page not found", doc.QuerySelector("h1")!.TextContent);
        Assert.NotNull(doc.QuerySelector(".site-footer"));
    }

    [Fact]
    public async Task The_powered_by_line_appears_only_when_a_platform_name_is_configured()
    {
        Assert.Null((await Page()).QuerySelector(".site-footer__powered"));
        var named = factory.ClientFor("localhost", new Dictionary<string, string?> { ["Platform:Name"] = "Sample Platform" });
        var doc = Parse(await named.GetStringAsync("/"));
        Assert.Equal("Powered by Sample Platform", doc.QuerySelector(".site-footer__powered")!.TextContent);
    }

    [Fact]
    public async Task A_tenant_with_stored_values_that_fail_contrast_still_renders_with_fallbacks()
    {
        var id = await factory.AddTenantAsync("lowcontrast", "Low Contrast Realty", TenantStatus.Active, "lowcontrast.test");
        await factory.WithDbAsync(async db =>
        {
            var t = await db.Tenants.FindAsync(id);
            t!.BrandBackground = "#FFFFFF"; t.BrandText = "#EEEEEE"; t.BrandPrimary = "red;}"; t.BrandHeader = "#abc"; t.BrandFooter = "#000000"; t.FontPair = "no-such-pair";
            return await db.SaveChangesAsync();
        });
        var client = factory.ClientFor("lowcontrast.test", SearchFactory.Deployed());
        var page = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var css = await client.GetStringAsync("/theme.css");
        Assert.Contains("--text: #1A1A1A;", css);
        Assert.Contains("--primary: #1A1A1A;", css);
        Assert.Contains("--header-bg: #1A1A1A;", css);
        Assert.Contains("--footer-bg: #000000;", css);
        Assert.DoesNotContain("@font-face", css);
        Assert.DoesNotContain("}body", css);
    }

    // ---- Media ----

    [Fact]
    public async Task The_seeded_logo_is_byte_identical_to_the_approved_file_in_the_repository_and_when_served()
    {
        const string approved = "a8716b68f7be2c327e0488ea4d9cedf9e0555d536049107772ba3becbe047272";
        var inRepo = File.ReadAllBytes(Path.Combine(RepoRoot.Path, "src", "ListingSearch.Web", "Data", "Seed", "tenants", "beautifulday", "logo.webp"));
        Assert.Equal(27652, inRepo.Length);
        Assert.Equal(approved, Sha256(inRepo));

        var client = factory.CreateClient();
        var src = (await Page()).QuerySelector(".site-header img")!.GetAttribute("src")!;
        var response = await client.GetAsync(src);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/webp", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(approved, Sha256(await response.Content.ReadAsByteArrayAsync()));
        Assert.Contains("immutable", response.Headers.CacheControl!.ToString());
        Assert.Contains("max-age=31536000", response.Headers.CacheControl.ToString());
    }

    [Fact]
    public void The_recorded_logo_dimensions_are_the_ones_in_the_files_webp_header()
    {
        var bytes = File.ReadAllBytes(Path.Combine(RepoRoot.Path, "src", "ListingSearch.Web", "Data", "Seed", "tenants", "beautifulday", "logo.webp"));
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal("VP8X", System.Text.Encoding.ASCII.GetString(bytes, 12, 4));
        var width = 1 + (bytes[24] | bytes[25] << 8 | bytes[26] << 16);
        var height = 1 + (bytes[27] | bytes[28] << 8 | bytes[29] << 16);
        Assert.Equal((Seeder.BeautifulDayLogoWidth, Seeder.BeautifulDayLogoHeight), (width, height));
    }

    [Theory]
    [InlineData("/media/does-not-exist.webp")]
    [InlineData("/media/00000000000000000000000000000000.webp")]
    [InlineData("/media/..%2Fappsettings.json")]
    [InlineData("/media/..%5Cappsettings.json")]
    [InlineData("/media/%2e%2e/appsettings.json")]
    [InlineData("/media/C%3A%5Cwindows%5Cwin.ini")]
    [InlineData("/media/")]
    public async Task Unknown_or_dangerous_media_names_are_404_and_never_leave_the_folder(string url)
    {
        var response = await factory.CreateClient().GetAsync(url);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain("ConnectionStrings", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_media_row_whose_file_is_missing_is_404()
    {
        var name = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant() + ".png";
        await factory.WithDbAsync(async db =>
        {
            db.MediaFiles.Add(new Media { FileName = name, ContentType = "image/png", Bytes = 1, Width = 1, Height = 1, CreatedUtc = DateTime.UtcNow });
            return await db.SaveChangesAsync();
        });
        Assert.Equal(HttpStatusCode.NotFound, (await factory.CreateClient().GetAsync("/media/" + name)).StatusCode);
    }

    // ---- Seeding of the brand sets (against the running app's own database) ----

    [Fact]
    public async Task The_brand_sets_are_recorded_and_the_seeded_columns_are_what_the_design_says()
    {
        await factory.WithDbAsync(async db =>
        {
            Assert.True(await db.SeedSets.AnyAsync(s => s.Name == "beautifulday-brand-1"));
            Assert.True(await db.SeedSets.AnyAsync(s => s.Name == "demo-brand-1"));
            var bd = await db.Tenants.Include(t => t.LogoMedia).SingleAsync(t => t.Key == "beautifulday");
            Assert.Equal("cormorant-dm-sans", bd.FontPair);
            Assert.Equal("Beautiful Day Realty", bd.LogoAlt);
            Assert.Equal((2000, 990), (bd.LogoMedia!.Width, bd.LogoMedia.Height));
            Assert.Equal(27652, bd.LogoMedia.Bytes);
            var demo = await db.Tenants.SingleAsync(t => t.Key == "demo");
            Assert.Null(demo.LogoMediaId);
            Assert.Null(demo.BrandSurfaceAlt);
            Assert.Equal("system", demo.FontPair);
            return 0;
        });
    }
}
