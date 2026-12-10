using System.Security.Cryptography;
using System.Text;

namespace ListingSearch.Web.Common;

/// <summary>The body of <c>/theme.css</c> for one tenant and the hash that versions it (LS section 9).</summary>
public sealed record ThemeCss(string Css, string Version)
{
    /// <summary>The theme for a resolved tenant (preset values are already folded into its brand, font pair and shape).</summary>
    public static ThemeCss For(Tenancy.TenantInfo tenant, ILogger? log = null) => Build(tenant.Brand, tenant.FontPair, log, tenant.Key, tenant.Shape);

    public static ThemeCss Build(BrandInput brand, string? fontPair, ILogger? log = null, string? tenantKey = null, ThemeShape? shape = null)
    {
        var palette = BrandPalette.Resolve(brand, problem => log?.LogWarning("Tenant {Tenant} branding: {Problem}; the fallback is used.", tenantKey, problem));
        var fonts = FontPairs.Resolve(fontPair);
        var sb = new StringBuilder(1200);
        foreach (var f in fonts.Faces)
            sb.Append("@font-face { font-family: '").Append(f.Family).Append("'; font-style: normal; font-weight: ").Append(f.Weight)
              .Append("; font-display: swap; src: url('/fonts/").Append(f.File).Append("') format('woff2'); }\n");
        sb.Append(":root {\n").Append(palette.ToCss());
        sb.Append("  --font-heading: ").Append(fonts.Heading).Append(";\n");
        sb.Append("  --font-body: ").Append(fonts.Body).Append(";\n");
        if (shape is not null)
        {
            sb.Append("  --rule: ").Append(shape.Rule.Hex).Append(";\n");
            sb.Append("  --footer-accent: ").Append(shape.FooterAccent.Hex).Append(";\n");
            sb.Append("  --radius-sm: ").Append(shape.Radius).Append(";\n");
            sb.Append("  --radius-md: ").Append(shape.Radius).Append(";\n");
            sb.Append("  --heading-weight: ").Append(shape.HeadingWeight).Append(";\n");
            sb.Append("  --heading-tracking: ").Append(shape.HeadingTracking).Append(";\n");
            sb.Append("  --logo-scale: ").Append(shape.LogoScale).Append(";\n");
            // The Signature footer logo has little empty space on its left, so the Classic pull-left offset is switched off.
            sb.Append("  --footer-logo-offset: 0;\n");
        }
        sb.Append("}\n");
        var css = sb.ToString();
        var version = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(css)))[..16].ToLowerInvariant();
        return new ThemeCss(css, version);
    }
}
