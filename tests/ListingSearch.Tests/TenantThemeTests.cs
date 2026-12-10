using System.Text.RegularExpressions;
using ListingSearch.Web.Common;

namespace ListingSearch.Tests;

/// <summary>The Signature preset: valid, readable, pinned to the design file, and every file it names exists.</summary>
public class TenantThemeTests
{
    private static readonly string Web = Path.Combine(RepoRoot.Path, "src", "ListingSearch.Web", "wwwroot");
    private static TenantTheme Signature => TenantThemes.Find("beautifulday", "signature")!;

    [Fact]
    public void Known_looks_are_classic_first_and_unknown_or_classic_find_no_preset()
    {
        Assert.Equal(["classic", "signature"], TenantThemes.Known("beautifulday"));
        Assert.Equal(["classic"], TenantThemes.Known("demo"));
        Assert.Equal(["classic"], TenantThemes.Known(null));
        Assert.Null(TenantThemes.Find("beautifulday", "classic"));
        Assert.Null(TenantThemes.Find("beautifulday", null));
        Assert.Null(TenantThemes.Find("beautifulday", "nope"));
        Assert.Null(TenantThemes.Find("demo", "signature"));
        Assert.NotNull(TenantThemes.Find("beautifulday", " Signature "));
    }

    [Fact]
    public void The_palette_validates_and_every_text_pairing_reads()
    {
        Assert.Null(BrandPalette.Validate(Signature.Brand).Error);
        var p = BrandPalette.Resolve(Signature.Brand, problem => Assert.Fail(problem));
        Assert.True(BrandColor.Ratio(p.Text, p.Bg) >= 4.5);
        Assert.True(BrandColor.Ratio(p.Heading, p.Bg) >= 4.5);
        Assert.True(BrandColor.Ratio(p.Muted, p.Bg) >= 4.5);   // the listing attribution line is muted text
        Assert.True(BrandColor.Ratio(p.Primary, p.Bg) >= 3.0);
        Assert.True(BrandColor.Ratio(p.OnPrimary, p.Primary) >= 4.5);
        Assert.True(BrandColor.Ratio(p.OnHeader, p.Header) >= 4.5);
        Assert.True(BrandColor.Ratio(p.OnFooter, p.Footer) >= 4.5);
        Assert.True(BrandColor.Ratio(Signature.Shape.FooterAccent, p.Footer) >= 4.5);   // the licence line
        Assert.True(BrandColor.Ratio(p.Muted, p.SurfaceAlt) >= 4.5);
        Assert.True(BrandColor.Ratio(p.Border, p.Bg) >= 3.0);
    }

    [Fact]
    public void The_values_are_pinned_to_the_design_stylesheet()
    {
        var css = File.ReadAllText(Path.Combine(RepoRoot.Path, "docs", "BDR-Signature", "signature.css")).ToLowerInvariant();
        foreach (var colour in new[] { Signature.Brand.Primary!, Signature.Brand.Background!, Signature.Brand.Text!, Signature.Brand.Footer!, Signature.Shape.Rule.Hex, Signature.Shape.FooterAccent.Hex })
            Assert.Contains(colour.ToLowerInvariant(), css);
        Assert.Contains("'playfair display'", css);
        Assert.Contains("'dm sans'", css);
        Assert.Contains("font-weight:400", css);
        Assert.Contains("letter-spacing:-.035em", css);
        Assert.Equal("playfair-dm-sans", Signature.FontPair);
        Assert.Equal(("0", 400, "-.03em", "1.3"), (Signature.Shape.Radius, Signature.Shape.HeadingWeight, Signature.Shape.HeadingTracking, Signature.Shape.LogoScale));
    }

    [Fact]
    public void The_logo_and_icon_files_exist_and_the_logos_have_the_recorded_size()
    {
        foreach (var logo in new[] { Signature.Header, Signature.Footer })
        {
            var bytes = File.ReadAllBytes(Path.Combine(Web, logo.Path.TrimStart('/').Replace('/', Path.DirectorySeparatorChar)));
            Assert.Equal("WEBPVP8X", System.Text.Encoding.ASCII.GetString(bytes, 8, 8));
            Assert.Equal((logo.Width, logo.Height), (1 + (bytes[24] | bytes[25] << 8 | bytes[26] << 16), 1 + (bytes[27] | bytes[28] << 8 | bytes[29] << 16)));
        }
        Assert.Contains("logo-dark", Signature.Footer.Path);
        Assert.True(File.Exists(Path.Combine(Web, Signature.IconPath!.TrimStart('/').Replace('/', Path.DirectorySeparatorChar))));
        Assert.True(File.Exists(Path.Combine(Web, Signature.TouchIconPath!.TrimStart('/').Replace('/', Path.DirectorySeparatorChar))));
    }

    [Fact]
    public void The_font_pair_has_its_files_and_licence_and_the_theme_css_without_a_shape_has_no_shape_tokens()
    {
        foreach (var face in FontPairs.Resolve("playfair-dm-sans").Faces)
            Assert.True(File.Exists(Path.Combine(Web, "fonts", face.File)), face.File);
        Assert.True(File.Exists(Path.Combine(Web, "fonts", "OFL-PlayfairDisplay.txt")));
        var plain = ThemeCss.Build(Signature.Brand, Signature.FontPair);
        Assert.DoesNotMatch(new Regex("--(rule|footer-accent|logo-scale|footer-logo-offset)"), plain.Css);
        Assert.Contains("--logo-scale: 1.3;", ThemeCss.Build(Signature.Brand, Signature.FontPair, null, null, Signature.Shape).Css);
    }
}
