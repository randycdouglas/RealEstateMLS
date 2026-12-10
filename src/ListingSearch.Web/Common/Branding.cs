// Ported from Storefront.Design/Branding.cs (BrandColor, the contrast maths and the refusal messages), then adapted for tenant branding:
// strict #RRGGBB only, five stored colours plus four optional ones (LS section 9), the palette resolved with documented fallbacks.
using System.Globalization;
using System.Text;

namespace ListingSearch.Web.Common;

/// <summary>An opaque sRGB colour. The only way a tenant-chosen colour reaches a page is as these three bytes, printed back as #RRGGBB.</summary>
public readonly record struct BrandColor(byte R, byte G, byte B)
{
    public static readonly BrandColor Black = new(0, 0, 0);
    public static readonly BrandColor White = new(255, 255, 255);

    public string Hex => string.Create(CultureInfo.InvariantCulture, $"#{R:X2}{G:X2}{B:X2}");

    /// <summary>Accepts #RRGGBB (either case), trimmed. Nothing else: no #RGB, names, functions, alpha or trailing text.</summary>
    public static bool TryParse(string? text, out BrandColor color)
    {
        color = default;
        if (text is null) return false;
        var s = text.Trim();
        if (s.Length != 7 || s[0] != '#') return false;
        for (var i = 1; i < s.Length; i++) if (!Uri.IsHexDigit(s[i])) return false;
        color = new BrandColor(Convert.ToByte(s.Substring(1, 2), 16), Convert.ToByte(s.Substring(3, 2), 16), Convert.ToByte(s.Substring(5, 2), 16));
        return true;
    }

    /// <summary>WCAG relative luminance.</summary>
    public double Luminance
    {
        get
        {
            static double Channel(byte v) { var c = v / 255.0; return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4); }
            return 0.2126 * Channel(R) + 0.7152 * Channel(G) + 0.0722 * Channel(B);
        }
    }

    public static double Ratio(BrandColor a, BrandColor b)
    {
        var (x, y) = (a.Luminance, b.Luminance);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    /// <summary>Per-channel integer interpolation: pct 0 is <paramref name="a"/>, 100 is <paramref name="b"/>.</summary>
    public static BrandColor Mix(BrandColor a, BrandColor b, int pct)
    {
        static byte L(byte x, byte y, int p) => (byte)((x * (100 - p) + y * p + 50) / 100);
        return new(L(a.R, b.R, pct), L(a.G, b.G, pct), L(a.B, b.B, pct));
    }

    /// <summary>Moves 1/255 per channel per step toward <paramref name="target"/> until <paramref name="met"/> holds (at most 255 steps; the target itself ends the walk).</summary>
    public static BrandColor Toward(BrandColor c, BrandColor target, Func<BrandColor, bool> met)
    {
        static byte Step(byte v, byte t) => v < t ? (byte)(v + 1) : v > t ? (byte)(v - 1) : v;
        for (var i = 0; i < 255 && !met(c); i++) c = new(Step(c.R, target.R), Step(c.G, target.G), Step(c.B, target.B));
        return c;
    }

    public static BrandColor Toward(BrandColor c, BrandColor target, BrandColor against, double ratio) => Toward(c, target, x => Ratio(x, against) >= ratio);

    /// <summary>White or black, whichever contrasts more with <paramref name="bg"/>. Ratio(c, white) * Ratio(c, black) = 21, so the larger is at least 4.58.</summary>
    public static BrandColor FarPole(BrandColor bg) => Ratio(bg, White) >= Ratio(bg, Black) ? White : Black;
}

/// <summary>The raw strings stored on a tenant. Nothing here is ever rendered; <see cref="BrandPalette"/> turns it into bytes.</summary>
public sealed record BrandInput(string? Background, string? Text, string? Primary, string? Header, string? Footer,
    string? SurfaceAlt = null, string? Heading = null, string? Muted = null, string? Border = null);

/// <summary>The contrast rules of LS section 9, one named function each so a test (and the L11 editor) can ask a single question.</summary>
public static class BrandRules
{
    public const double Body = 4.5, Large = 3.0;

    public static bool TextOnBackground(BrandColor text, BrandColor bg) => BrandColor.Ratio(text, bg) >= Body;
    public static bool HeadingOnBackground(BrandColor heading, BrandColor bg) => BrandColor.Ratio(heading, bg) >= Body;
    public static bool MutedOnBackground(BrandColor muted, BrandColor bg) => BrandColor.Ratio(muted, bg) >= Body;
    public static bool PrimaryOnBackground(BrandColor primary, BrandColor bg) => BrandColor.Ratio(primary, bg) >= Large;
    public static bool PrimaryWithItsOnColor(BrandColor primary, BrandColor onPrimary) => BrandColor.Ratio(primary, onPrimary) >= Body;
}

/// <summary>Everything the stylesheet needs from a tenant, final and valid. Built only by <see cref="Resolve"/>.</summary>
public sealed record BrandPalette(
    BrandColor Bg, BrandColor Text, BrandColor Primary, BrandColor Header, BrandColor Footer,
    BrandColor OnPrimary, BrandColor OnHeader, BrandColor OnFooter,
    BrandColor SurfaceAlt, BrandColor Heading, BrandColor Muted, BrandColor Border)
{
    /// <summary>The platform default, a black-on-white family. Also the fallback for any stored value that fails.</summary>
    public static readonly BrandPalette Platform = Derive(BrandColor.White, new(0x1A, 0x1A, 0x1A), new(0x1A, 0x1A, 0x1A), new(0x1A, 0x1A, 0x1A), new(0x1A, 0x1A, 0x1A), null, null, null, null);

    /// <summary>On-colour: the tenant's background when it reads 4.5:1 on the band, else whichever of white and black contrasts more.</summary>
    public static BrandColor On(BrandColor band, BrandColor bg) => BrandColor.Ratio(bg, band) >= BrandRules.Body ? bg : BrandColor.FarPole(band);

    /// <summary>Derives the optional values that are absent (or refused) from valid, already-checked required ones.</summary>
    public static BrandPalette Derive(BrandColor bg, BrandColor text, BrandColor primary, BrandColor header, BrandColor footer,
        BrandColor? surfaceAlt, BrandColor? heading, BrandColor? muted, BrandColor? border)
    {
        var derivedMuted = BrandColor.Toward(BrandColor.Mix(text, bg, 30), text, bg, BrandRules.Body);
        var derivedBorder = BrandColor.Toward(BrandColor.Mix(text, bg, 50), text, bg, BrandRules.Large);
        return new BrandPalette(bg, text, primary, header, footer, On(primary, bg), On(header, bg), On(footer, bg),
            surfaceAlt ?? BrandColor.Mix(bg, text, 12),
            heading is { } h && BrandRules.HeadingOnBackground(h, bg) ? h : text,
            muted is { } m && BrandRules.MutedOnBackground(m, bg) ? m : derivedMuted,
            border ?? derivedBorder);
    }

    /// <summary>
    /// Total function used when rendering. A stored value that does not parse or fails its contrast rule falls back to the platform default for that
    /// property (optional values to their derivation), and each fallback is reported through <paramref name="fellBack"/> so it can be logged.
    /// </summary>
    public static BrandPalette Resolve(BrandInput input, Action<string>? fellBack = null)
    {
        var d = Platform;
        BrandColor Required(string name, string? stored, BrandColor fallback)
        {
            if (BrandColor.TryParse(stored, out var c)) return c;
            if (!string.IsNullOrWhiteSpace(stored)) fellBack?.Invoke($"{name} is not a #RRGGBB colour");
            return fallback;
        }
        BrandColor? Optional(string name, string? stored)
        {
            if (string.IsNullOrWhiteSpace(stored)) return null;
            if (BrandColor.TryParse(stored, out var c)) return c;
            fellBack?.Invoke($"{name} is not a #RRGGBB colour");
            return null;
        }

        var bg = Required("Background", input.Background, d.Bg);
        var text = Required("Text", input.Text, d.Text);
        var primary = Required("Primary", input.Primary, d.Primary);
        if (!BrandRules.TextOnBackground(text, bg)) { fellBack?.Invoke("Text fails 4.5:1 on the background"); text = d.Text; }
        if (!BrandRules.PrimaryOnBackground(primary, bg)) { fellBack?.Invoke("Primary fails 3:1 on the background"); primary = d.Primary; }
        if (!BrandRules.TextOnBackground(text, bg) || !BrandRules.PrimaryOnBackground(primary, bg))
        {
            fellBack?.Invoke("The platform colours do not read on this background; the platform palette is used for text, primary and background");
            (bg, text, primary) = (d.Bg, d.Text, d.Primary);
        }

        var heading = Optional("Heading", input.Heading);
        if (heading is { } h && !BrandRules.HeadingOnBackground(h, bg)) { fellBack?.Invoke("Heading fails 4.5:1 on the background"); heading = null; }
        var muted = Optional("Muted", input.Muted);
        if (muted is { } m && !BrandRules.MutedOnBackground(m, bg)) { fellBack?.Invoke("Muted fails 4.5:1 on the background"); muted = null; }

        return Derive(bg, text, primary, Required("Header", input.Header, d.Header), Required("Footer", input.Footer, d.Footer),
            Optional("Surface", input.SurfaceAlt), heading, muted, Optional("Border", input.Border));
    }

    private static string Trunc(double ratio) => (Math.Floor(ratio * 10) / 10).ToString("0.0", CultureInfo.InvariantCulture);

    /// <summary>
    /// Admin-time check (L11 refuses a value with this reason before it is stored): the first problem as a message, and where one exists a suggested
    /// replacement for the single offending field. Never changes a chosen colour.
    /// </summary>
    public static (string? Error, BrandInput? Suggestion) Validate(BrandInput input)
    {
        (string Name, string? Value, string Example)[] required =
        [
            ("Background", input.Background, "#FFFFFF"), ("Text", input.Text, "#1A1A1A"), ("Primary", input.Primary, "#0B5CAD"),
            ("Header", input.Header, "#1A1A1A"), ("Footer", input.Footer, "#1A1A1A")
        ];
        foreach (var (name, value, example) in required)
            if (!BrandColor.TryParse(value, out _)) return ($"{name} must be a colour like {example}.", null);
        (string Name, string? Value)[] optional = [("Surface", input.SurfaceAlt), ("Heading", input.Heading), ("Muted", input.Muted), ("Border", input.Border)];
        foreach (var (name, value) in optional)
            if (!string.IsNullOrWhiteSpace(value) && !BrandColor.TryParse(value, out _)) return ($"{name} must be a colour like #1A1A1A, or empty.", null);

        BrandColor.TryParse(input.Background, out var bg);
        BrandColor.TryParse(input.Text, out var text);
        BrandColor.TryParse(input.Primary, out var primary);

        if (!BrandRules.TextOnBackground(text, bg))
        {
            var fix = BrandColor.Toward(text, BrandColor.FarPole(bg), bg, BrandRules.Body);
            return ($"Text {text.Hex} on background {bg.Hex} is {Trunc(BrandColor.Ratio(text, bg))}:1; body text needs 4.5:1. Try {fix.Hex}.", input with { Text = fix.Hex });
        }
        if (!BrandRules.PrimaryOnBackground(primary, bg))
        {
            var fix = BrandColor.Toward(primary, text, bg, BrandRules.Large);
            return ($"Primary {primary.Hex} on background {bg.Hex} is {Trunc(BrandColor.Ratio(primary, bg))}:1; buttons, links and focus rings need 3:1. Try {fix.Hex}.", input with { Primary = fix.Hex });
        }
        if (BrandColor.TryParse(input.Heading, out var heading) && !BrandRules.HeadingOnBackground(heading, bg))
        {
            var fix = BrandColor.Toward(heading, BrandColor.FarPole(bg), bg, BrandRules.Body);
            return ($"Heading {heading.Hex} on background {bg.Hex} is {Trunc(BrandColor.Ratio(heading, bg))}:1; headings need 4.5:1. Try {fix.Hex}.", input with { Heading = fix.Hex });
        }
        if (BrandColor.TryParse(input.Muted, out var muted) && !BrandRules.MutedOnBackground(muted, bg))
        {
            var fix = BrandColor.Toward(muted, BrandColor.FarPole(bg), bg, BrandRules.Body);
            return ($"Muted text {muted.Hex} on background {bg.Hex} is {Trunc(BrandColor.Ratio(muted, bg))}:1; it needs 4.5:1. Try {fix.Hex}.", input with { Muted = fix.Hex });
        }
        return (null, null);
    }

    /// <summary>The custom properties, one per line. Built from bytes only, so no tenant text can reach CSS.</summary>
    public string ToCss()
    {
        var sb = new StringBuilder(500);
        void P(string name, BrandColor c) => sb.Append("  --").Append(name).Append(": ").Append(c.Hex).Append(";\n");
        P("bg", Bg); P("text", Text); P("primary", Primary); P("header-bg", Header); P("footer-bg", Footer);
        P("on-primary", OnPrimary); P("on-header", OnHeader); P("on-footer", OnFooter);
        P("surface-alt", SurfaceAlt); P("heading", Heading); P("muted", Muted); P("border", Border);
        return sb.ToString();
    }
}

/// <summary>A font pair from the platform catalogue (LS section 9). Tenants choose a key; the stacks and files are ours.</summary>
public sealed record FontPair(string Key, string Heading, string Body, IReadOnlyList<FontFace> Faces);

public sealed record FontFace(string Family, string File, string Weight);

public static class FontPairs
{
    public const string Default = "system";

    public static readonly IReadOnlyList<FontPair> All =
    [
        new("system", "Georgia, 'Times New Roman', serif", "system-ui, -apple-system, 'Segoe UI', Roboto, Arial, sans-serif", []),
        new("cormorant-dm-sans", "'Cormorant Garamond', Georgia, serif", "'DM Sans', Arial, sans-serif",
        [
            new FontFace("Cormorant Garamond", "cormorant-garamond.woff2", "300 700"),
            new FontFace("DM Sans", "dm-sans.woff2", "100 1000")
        ]),
        new("playfair-dm-sans", "'Playfair Display', Georgia, 'Times New Roman', serif", "'DM Sans', Arial, sans-serif",
        [
            new FontFace("Playfair Display", "playfair-display.woff2", "400 600"),
            new FontFace("DM Sans", "dm-sans.woff2", "100 1000")
        ])
    ];

    /// <summary>An unknown or blank key behaves as <c>system</c>.</summary>
    public static FontPair Resolve(string? key) =>
        All.FirstOrDefault(p => string.Equals(p.Key, key?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? All[0];
}
