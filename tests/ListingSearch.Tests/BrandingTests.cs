using System.Text.RegularExpressions;
using ListingSearch.Web.Common;

namespace ListingSearch.Tests;

public class BrandingTests
{
    private static readonly Regex CssShape = new(@"^(  --[a-z-]+: #[0-9A-F]{6};\n)+$");

    private static BrandInput Bd => new("#F8F5EF", "#292929", "#000000", "#000000", "#000000", "#D6CEC3", "#171717", "#57534E", "#807970");
    private static BrandInput Demo => new("#FFFFFF", "#1F2933", "#0B5CAD", "#0B5CAD", "#1F2933");

    // ---- Parsing (strict #RRGGBB only) ----

    [Theory]
    [InlineData("#E01922", "#E01922")]
    [InlineData("#e01922", "#E01922")]
    [InlineData("  #e01922  ", "#E01922")]
    [InlineData("#000000", "#000000")]
    public void Hex_parsing_accepts_only_six_digit_hex_colours(string raw, string expected)
    {
        Assert.True(BrandColor.TryParse(raw, out var c));
        Assert.Equal(expected, c.Hex);
    }

    [Theory]
    [InlineData("#fff")]
    [InlineData("#FFF")]
    [InlineData("#1a2")]
    [InlineData("red")]
    [InlineData("white")]
    [InlineData("rgb(0,0,0)")]
    [InlineData("rgb(0 0 0)")]
    [InlineData("#112233 foo")]
    [InlineData("#112233;")]
    [InlineData("#ggg")]
    [InlineData("#gggggg")]
    [InlineData("red;}body{display:none}")]
    [InlineData("url(x)")]
    [InlineData("#fff;--x:y")]
    [InlineData("#12345678")]
    [InlineData("#12345")]
    [InlineData("e01922")]
    [InlineData("#😀😀")]
    [InlineData("")]
    [InlineData(null)]
    public void Hex_parsing_rejects_everything_else(string? raw) => Assert.False(BrandColor.TryParse(raw, out _));

    // ---- Derivations ----

    [Fact]
    public void Output_is_only_custom_properties_with_six_digit_hex()
    {
        foreach (var input in new[] { Bd, Demo })
        {
            var css = BrandPalette.Resolve(input).ToCss();
            Assert.Matches(CssShape, css);
            Assert.Equal(12, css.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        }
    }

    [Fact]
    public void The_first_tenants_stored_values_pass_through_unchanged()
    {
        var css = BrandPalette.Resolve(Bd).ToCss();
        foreach (var line in new[]
        {
            "--bg: #F8F5EF;", "--text: #292929;", "--primary: #000000;", "--header-bg: #000000;", "--footer-bg: #000000;", "--surface-alt: #D6CEC3;",
            "--heading: #171717;", "--muted: #57534E;", "--border: #807970;", "--on-header: #F8F5EF;", "--on-footer: #F8F5EF;", "--on-primary: #F8F5EF;"
        })
            Assert.Contains(line, css);
    }

    [Fact]
    public void Absent_optional_values_are_derived_from_background_and_text()
    {
        BrandColor.TryParse("#FFFFFF", out var bg);
        BrandColor.TryParse("#1F2933", out var text);
        var p = BrandPalette.Resolve(Demo);
        Assert.Equal(BrandColor.Mix(bg, text, 12), p.SurfaceAlt);   // background mixed 12 % toward text
        Assert.Equal(text, p.Heading);                              // heading = text
        Assert.True(BrandRules.MutedOnBackground(p.Muted, bg));     // muted: text mixed 30 % toward background, darkened until 4.5:1
        Assert.True(BrandColor.Ratio(p.Border, bg) >= 3.0);         // border: at least 3:1
        Assert.NotEqual(p.Text, p.Muted);
    }

    [Fact]
    public void Muted_starts_at_thirty_percent_and_is_walked_toward_the_text_until_it_passes()
    {
        // Grey text on white: the 30 % mix is far too pale, so the walk must have moved it, and the result must be the first value that passes.
        var p = BrandPalette.Resolve(new BrandInput("#FFFFFF", "#444444", "#444444", "#444444", "#444444"));
        BrandColor.TryParse("#444444", out var text);
        var start = BrandColor.Mix(text, BrandColor.White, 30);
        Assert.False(BrandRules.MutedOnBackground(start, BrandColor.White));
        Assert.True(BrandRules.MutedOnBackground(p.Muted, BrandColor.White));
        Assert.True(p.Muted.R < start.R);
    }

    [Fact]
    public void On_colours_are_the_background_when_it_reads_on_the_band_else_the_far_pole()
    {
        BrandColor.TryParse("#F8F5EF", out var ivory);
        Assert.Equal(ivory, BrandPalette.Resolve(Bd).OnHeader);
        // A pale band under an ivory page: the ivory cannot read on it, so black does.
        var pale = BrandPalette.Resolve(new BrandInput("#F8F5EF", "#292929", "#292929", "#EEEEEE", "#EEEEEE"));
        Assert.Equal(BrandColor.Black, pale.OnHeader);
        Assert.Equal(BrandColor.Black, pale.OnFooter);
        // A dark page with a light band.
        var inverted = BrandPalette.Resolve(new BrandInput("#101112", "#FFFFFF", "#FFFFFF", "#FFFFFF", "#101112"));
        Assert.Equal(new BrandColor(0x10, 0x11, 0x12), inverted.OnHeader);
        Assert.Equal(new BrandColor(0x10, 0x11, 0x12), inverted.OnPrimary);
    }

    [Fact]
    public void Resolution_is_deterministic()
    {
        Assert.Equal(BrandPalette.Resolve(Bd), BrandPalette.Resolve(Bd));
        Assert.Equal(BrandPalette.Resolve(Demo).ToCss(), BrandPalette.Resolve(Demo).ToCss());
    }

    // ---- Contrast rules: one passing and one failing value each ----

    [Fact]
    public void Each_contrast_rule_has_a_passing_and_a_failing_value()
    {
        var white = BrandColor.White;
        BrandColor C(string hex) { BrandColor.TryParse(hex, out var c); return c; }

        Assert.True(BrandRules.TextOnBackground(C("#767676"), white));        // 4.54
        Assert.False(BrandRules.TextOnBackground(C("#777777"), white));        // 4.48
        Assert.True(BrandRules.HeadingOnBackground(C("#595959"), white));
        Assert.False(BrandRules.HeadingOnBackground(C("#999999"), white));
        Assert.True(BrandRules.MutedOnBackground(C("#6B6B6B"), white));
        Assert.False(BrandRules.MutedOnBackground(C("#8A8A8A"), white));
        Assert.True(BrandRules.PrimaryOnBackground(C("#949494"), white));      // 3.03
        Assert.False(BrandRules.PrimaryOnBackground(C("#A0A0A0"), white));     // 2.6
        Assert.True(BrandRules.PrimaryWithItsOnColor(C("#0B5CAD"), white));
        Assert.False(BrandRules.PrimaryWithItsOnColor(C("#0B5CAD"), C("#3377CC")));
    }

    [Fact]
    public void The_primary_on_colour_always_reads_on_the_primary()
    {
        var rng = new Random(20261208);
        for (var i = 0; i < 500; i++)
        {
            var bg = new BrandColor((byte)rng.Next(256), (byte)rng.Next(256), (byte)rng.Next(256));
            var primary = new BrandColor((byte)rng.Next(256), (byte)rng.Next(256), (byte)rng.Next(256));
            Assert.True(BrandRules.PrimaryWithItsOnColor(primary, BrandPalette.On(primary, bg)), $"{bg.Hex} {primary.Hex}");
        }
    }

    // ---- Admin-time validation (refuse with a reason and a suggestion) ----

    [Fact]
    public void Valid_input_has_no_error()
    {
        Assert.Equal((null, null), BrandPalette.Validate(Bd));
        Assert.Equal((null, null), BrandPalette.Validate(Demo));
    }

    [Fact]
    public void Low_contrast_text_is_refused_with_a_passing_suggestion_and_the_choice_is_never_altered()
    {
        var input = Demo with { Background = "#FFFFFF", Text = "#9A9FA4" };
        var (error, suggestion) = BrandPalette.Validate(input);
        Assert.Matches(@"^Text #9A9FA4 on background #FFFFFF is \d\.\d:1; body text needs 4\.5:1\. Try #[0-9A-F]{6}\.$", error);
        Assert.NotNull(suggestion);
        Assert.Equal("#FFFFFF", suggestion!.Background);
        Assert.True(BrandColor.TryParse(suggestion.Text, out var fix));
        Assert.EndsWith($"Try {fix.Hex}.", error);
        Assert.True(BrandRules.TextOnBackground(fix, BrandColor.White));
        Assert.Equal((null, null), BrandPalette.Validate(suggestion));
        Assert.Equal("#9A9FA4", input.Text);
    }

    [Fact]
    public void A_pale_primary_is_refused_with_a_suggestion_toward_the_text_colour()
    {
        var (error, suggestion) = BrandPalette.Validate(Demo with { Primary = "#FFD24A" });
        Assert.Contains("Primary #FFD24A on background #FFFFFF", error);
        Assert.True(BrandColor.TryParse(suggestion!.Primary, out var fix));
        Assert.True(BrandRules.PrimaryOnBackground(fix, BrandColor.White));
        Assert.Equal((null, null), BrandPalette.Validate(suggestion));
    }

    [Fact]
    public void A_pale_heading_and_a_pale_muted_value_are_refused()
    {
        var (headingError, headingFix) = BrandPalette.Validate(Bd with { Heading = "#C0B8A8" });
        Assert.Contains("Heading #C0B8A8", headingError);
        Assert.Equal((null, null), BrandPalette.Validate(headingFix!));
        var (mutedError, mutedFix) = BrandPalette.Validate(Bd with { Muted = "#B0A898" });
        Assert.Contains("Muted text #B0A898", mutedError);
        Assert.Equal((null, null), BrandPalette.Validate(mutedFix!));
    }

    [Fact]
    public void Invalid_hex_in_any_field_is_an_error_without_markup_characters()
    {
        foreach (var bad in new[]
                 {
                     Demo with { Background = "red" }, Demo with { Text = "#fff;}x{" }, Demo with { Primary = "url(x)" }, Demo with { Header = "#abc" },
                     Demo with { Footer = null }, Demo with { Heading = "nope" }, Demo with { Border = "#12" }
                 })
        {
            var (error, _) = BrandPalette.Validate(bad);
            Assert.NotNull(error);
            Assert.DoesNotContain("}", error);
        }
    }

    // ---- Resolution: a failing stored value falls back and rendering still works ----

    [Fact]
    public void A_failing_stored_value_falls_back_to_the_platform_value_and_reports_it()
    {
        var problems = new List<string>();
        var p = BrandPalette.Resolve(Demo with { Text = "#CCCCCC" }, problems.Add);
        Assert.Equal(BrandPalette.Platform.Text, p.Text);
        Assert.Contains(problems, x => x.Contains("Text fails 4.5:1"));
        Assert.Equal(new BrandColor(0x0B, 0x5C, 0xAD), p.Primary);   // untouched values stay
    }

    [Fact]
    public void A_malformed_stored_value_falls_back_and_never_reaches_the_output()
    {
        var problems = new List<string>();
        var p = BrandPalette.Resolve(Demo with { Primary = "red;}body{display:none}", Header = "#abc", Muted = "javascript:1" }, problems.Add);
        Assert.Matches(CssShape, p.ToCss());
        Assert.DoesNotContain("display", p.ToCss());
        Assert.Equal(BrandPalette.Platform.Primary, p.Primary);
        Assert.Equal(BrandPalette.Platform.Header, p.Header);
        Assert.True(problems.Count >= 3);
    }

    [Fact]
    public void A_failing_optional_value_falls_back_to_its_derivation()
    {
        var p = BrandPalette.Resolve(Bd with { Heading = "#D0C8B8", Muted = "#D0C8B8" });
        Assert.Equal(p.Text, p.Heading);
        Assert.True(BrandRules.MutedOnBackground(p.Muted, p.Bg));
    }

    [Fact]
    public void Nothing_stored_resolves_to_the_platform_palette()
    {
        Assert.Equal(BrandPalette.Platform, BrandPalette.Resolve(new BrandInput(null, null, null, null, null)));
    }

    [Fact]
    public void Every_resolved_pair_meets_its_threshold_over_a_deterministic_sweep()
    {
        var rng = new Random(20261209);
        string Hex() => $"#{rng.Next(0, 256):X2}{rng.Next(0, 256):X2}{rng.Next(0, 256):X2}";
        var failures = new List<string>();
        for (var i = 0; i < 3000; i++)
        {
            var input = new BrandInput(Hex(), Hex(), Hex(), Hex(), Hex(), i % 2 == 0 ? Hex() : null, i % 3 == 0 ? Hex() : null, i % 5 == 0 ? Hex() : null, i % 7 == 0 ? Hex() : null);
            var p = BrandPalette.Resolve(input);
            void Need(string what, bool ok) { if (!ok) failures.Add($"{input} {what}"); }
            Need("text/bg", BrandRules.TextOnBackground(p.Text, p.Bg));
            Need("heading/bg", BrandRules.HeadingOnBackground(p.Heading, p.Bg));
            Need("muted/bg", BrandRules.MutedOnBackground(p.Muted, p.Bg));
            Need("primary/bg", BrandRules.PrimaryOnBackground(p.Primary, p.Bg));
            Need("primary/on-primary", BrandRules.PrimaryWithItsOnColor(p.Primary, p.OnPrimary));
            Need("on-header/header", BrandColor.Ratio(p.OnHeader, p.Header) >= 4.5);
            Need("on-footer/footer", BrandColor.Ratio(p.OnFooter, p.Footer) >= 4.5);
            Need("shape", CssShape.IsMatch(p.ToCss()));
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures.Take(10)));
    }

    // ---- Fonts ----

    [Fact]
    public void Font_pairs_resolve_to_the_catalogue_and_an_unknown_key_is_system()
    {
        Assert.Equal("cormorant-dm-sans", FontPairs.Resolve("cormorant-dm-sans").Key);
        Assert.Equal("cormorant-dm-sans", FontPairs.Resolve(" Cormorant-DM-Sans ").Key);
        Assert.Equal("system", FontPairs.Resolve(null).Key);
        Assert.Equal("system", FontPairs.Resolve("comic-sans").Key);
        Assert.Equal("system", FontPairs.Resolve("x\"; } body { display:none").Key);
        Assert.Empty(FontPairs.Resolve("system").Faces);
        Assert.Equal(2, FontPairs.Resolve("cormorant-dm-sans").Faces.Count);
    }
}
