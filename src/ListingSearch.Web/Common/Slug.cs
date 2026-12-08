using System.Text;

namespace ListingSearch.Web.Common;

public static class Slug
{
    /// <summary>Lower-case ASCII letters and digits separated by single hyphens; anything else is a separator. Never null, never starts or ends with a hyphen.</summary>
    public static string Make(params string?[] parts)
    {
        var sb = new StringBuilder();
        var pendingHyphen = false;
        foreach (var part in parts)
        {
            if (string.IsNullOrWhiteSpace(part)) continue;
            foreach (var ch in part)
            {
                var c = char.ToLowerInvariant(ch);
                if (c is >= 'a' and <= 'z' or >= '0' and <= '9')
                {
                    if (pendingHyphen && sb.Length > 0) sb.Append('-');
                    pendingHyphen = false;
                    sb.Append(c);
                }
                else pendingHyphen = true;
            }
            pendingHyphen = true;
        }
        return sb.ToString();
    }
}
