namespace ListingSearch.Web.Common;

/// <summary>The shape values a preset adds to <c>/theme.css</c>: hairline rule colour, footer accent, corner radius, heading weight and tracking, logo scale.</summary>
public sealed record ThemeShape(BrandColor Rule, BrandColor FooterAccent, string Radius, int HeadingWeight, string HeadingTracking, string LogoScale);

/// <summary>A logo shipped as a static file of the platform (CSP stays 'self').</summary>
public sealed record PresetLogo(string Path, int Width, int Height);

public sealed record TenantTheme(string Key, BrandInput Brand, string FontPair, ThemeShape Shape, PresetLogo Header, PresetLogo Footer, string? IconPath, string? TouchIconPath);

/// <summary>
/// The platform catalogue of looks a brokerage may choose, keyed by tenant and theme key (appearance sync, B2). "classic" is not in the catalogue: it is the tenant's own Brand* columns.
/// Values are pinned by test to docs/BDR-Signature/signature.css.
/// </summary>
public static class TenantThemes
{
    public const string Classic = "classic";

    private static BrandColor C(string hex) => BrandColor.TryParse(hex, out var c) ? c : throw new InvalidOperationException("Bad preset colour " + hex);

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<TenantTheme>> Catalogue = new Dictionary<string, IReadOnlyList<TenantTheme>>(StringComparer.OrdinalIgnoreCase)
    {
        ["beautifulday"] =
        [
            new TenantTheme("signature",
                new BrandInput(Background: "#FAF7EF", Text: "#292D2B", Primary: "#203E36", Header: "#FAF7EF", Footer: "#172F29", SurfaceAlt: "#FFFFFF", Heading: null, Muted: null, Border: "#767064"),
                "playfair-dm-sans",
                new ThemeShape(C("#DDD6C8"), C("#E1C48D"), "0", 400, "-.03em", "1.3"),
                new PresetLogo("/brand/beautifulday/signature/logo-light-440.webp", 440, 221),
                new PresetLogo("/brand/beautifulday/signature/logo-dark-440.webp", 440, 221),
                "/brand/beautifulday/signature/favicon.ico",
                "/brand/beautifulday/signature/apple-touch-icon.png")
        ]
    };

    /// <summary>"classic" followed by the tenant's presets (just "classic" for a tenant with none).</summary>
    public static IReadOnlyList<string> Known(string? tenantKey) =>
        [Classic, .. (tenantKey is not null && Catalogue.TryGetValue(tenantKey, out var list) ? list.Select(t => t.Key) : [])];

    /// <summary>The preset, or null for classic, blank and unknown keys.</summary>
    public static TenantTheme? Find(string? tenantKey, string? themeKey) =>
        tenantKey is not null && !string.IsNullOrWhiteSpace(themeKey) && Catalogue.TryGetValue(tenantKey, out var list)
            ? list.FirstOrDefault(t => string.Equals(t.Key, themeKey.Trim(), StringComparison.OrdinalIgnoreCase)) : null;
}
