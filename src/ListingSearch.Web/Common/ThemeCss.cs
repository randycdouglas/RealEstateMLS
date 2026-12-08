using System.Security.Cryptography;
using System.Text;

namespace ListingSearch.Web.Common;

/// <summary>The body of <c>/theme.css</c> for one tenant and the hash that versions it (LS section 9).</summary>
public sealed record ThemeCss(string Css, string Version)
{
    public static ThemeCss Build(BrandInput brand, string? fontPair, ILogger? log = null, string? tenantKey = null)
    {
        var palette = BrandPalette.Resolve(brand, problem => log?.LogWarning("Tenant {Tenant} branding: {Problem}; the fallback is used.", tenantKey, problem));
        var fonts = FontPairs.Resolve(fontPair);
        var sb = new StringBuilder(1200);
        foreach (var f in fonts.Faces)
            sb.Append("@font-face { font-family: '").Append(f.Family).Append("'; font-style: normal; font-weight: ").Append(f.Weight)
              .Append("; font-display: swap; src: url('/fonts/").Append(f.File).Append("') format('woff2'); }\n");
        sb.Append(":root {\n").Append(palette.ToCss());
        sb.Append("  --font-heading: ").Append(fonts.Heading).Append(";\n");
        sb.Append("  --font-body: ").Append(fonts.Body).Append(";\n}\n");
        var css = sb.ToString();
        var version = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(css)))[..16].ToLowerInvariant();
        return new ThemeCss(css, version);
    }
}
