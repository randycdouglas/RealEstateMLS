using System.Text.RegularExpressions;
using ListingSearch.Web.Common;

namespace ListingSearch.Tests;

public class StylesheetTests
{
    private static readonly string Web = Path.Combine(RepoRoot.Path, "src", "ListingSearch.Web");
    private static readonly string[] ColourNames =
        ["white", "black", "red", "green", "blue", "gray", "grey", "silver", "yellow", "orange", "purple", "pink", "brown", "navy", "teal", "maroon", "ivory", "beige", "gold", "tan"];

    private static string Css() => File.ReadAllText(Path.Combine(Web, "wwwroot", "css", "search.css"));

    private static string StripComments(string css) => Regex.Replace(css, @"/\*.*?\*/", "", RegexOptions.Singleline);

    /// <summary>The stylesheet with its first :root block removed (the platform defaults and the fixed values).</summary>
    private static string WithoutRoot(string css)
    {
        var start = css.IndexOf(":root", StringComparison.Ordinal);
        var end = css.IndexOf('}', start);
        return css[..start] + css[(end + 1)..];
    }

    private static string FirstRoot(string css)
    {
        var start = css.IndexOf(":root", StringComparison.Ordinal);
        return css[start..(css.IndexOf('}', start) + 1)];
    }

    [Fact]
    public void No_colour_literal_appears_in_search_css_outside_the_first_root_block()
    {
        var rest = WithoutRoot(StripComments(Css()));
        Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,8}\b", rest);
        Assert.DoesNotMatch(@"\b(rgb|rgba|hsl|hsla|hwb|lab|lch|oklab|oklch)\(", rest);
        foreach (var name in ColourNames) Assert.DoesNotMatch($@"(?<![\w-]){name}(?![\w-])", rest);
        Assert.DoesNotContain("!important", rest.Replace("animation: none !important", "").Replace("scroll-behavior: auto !important", "").Replace("transition: none !important", ""));
    }

    [Fact]
    public void There_is_exactly_one_root_block_and_it_holds_the_defaults_and_the_fixed_values()
    {
        var css = StripComments(Css());
        Assert.Single(Regex.Matches(css, @":root\s*\{"));
        var root = FirstRoot(css);
        foreach (var fixedValue in new[] { "--error: #A12626;", "--success: #245B38;", "--card: #FFFFFF;", "--radius-sm: 2px;", "--radius-md: 6px;", "--container: 80rem;" })
            Assert.Contains(fixedValue, root);
    }

    [Fact]
    public void The_platform_defaults_in_the_stylesheet_equal_the_platform_palette()
    {
        var root = FirstRoot(StripComments(Css()));
        foreach (var line in BrandPalette.Platform.ToCss().Split('\n', StringSplitOptions.RemoveEmptyEntries))
            Assert.Contains(line.Trim(), root);
        var system = FontPairs.Resolve("system");
        Assert.Contains($"--font-heading: {system.Heading};", root);
        Assert.Contains($"--font-body: {system.Body};", root);
    }

    [Fact]
    public void The_stylesheet_uses_the_theme_properties_and_no_font_family_literal_outside_root()
    {
        var css = StripComments(Css());
        foreach (var property in new[] { "--bg", "--text", "--primary", "--header-bg", "--footer-bg", "--on-primary", "--on-header", "--on-footer", "--surface-alt", "--heading", "--muted", "--border", "--font-heading", "--font-body" })
            Assert.Contains($"var({property})", css);
        Assert.DoesNotMatch(@"font-family:(?!\s*var\()", WithoutRoot(css));
        Assert.DoesNotContain("@font-face", css);   // the font rules belong to /theme.css
    }

    [Fact]
    public void No_razor_file_contains_a_colour_literal()
    {
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Web, "Components"), "*.razor", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotMatch(@"#[0-9a-fA-F]{6}\b", text);
            Assert.DoesNotMatch(@"#[0-9a-fA-F]{3}\b(?![\w-])", text.Replace("#main", ""));
            Assert.DoesNotMatch(@"\b(rgb|rgba|hsl|hsla)\(", text);
        }
    }
}
