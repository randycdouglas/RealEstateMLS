using System.Text;

namespace ListingSearch.Web.Listings;

/// <summary>The listing area of a source: a comma list of parish (county) names, kept canonical so two spellings of the same list compare equal. Pure; no EF, no network (L10-A).</summary>
public static class AreaFilter
{
    public const int MaxNames = 20, MaxNameLength = 80;

    /// <summary>Splits a stored list on commas, trims, drops blanks.</summary>
    public static IReadOnlyList<string> Parse(string? stored) =>
        string.IsNullOrWhiteSpace(stored) ? [] : stored.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    /// <summary>Parsed, sorted (ordinal, ignoring case) and joined with commas; null when empty.</summary>
    public static string? Canonical(string? stored)
    {
        var names = Parse(stored).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        return names.Count == 0 ? null : string.Join(',', names);
    }

    /// <summary>Validates and normalizes names typed by an owner. Empty means everywhere (<paramref name="stored"/> null).</summary>
    public static bool TryNormalize(IEnumerable<string?> names, out string? stored, out string error)
    {
        stored = null; error = "";
        var clean = new List<string>();
        foreach (var raw in names)
        {
            var name = CollapseSpaces(raw);
            if (name.Length == 0) continue;
            if (name.Length > MaxNameLength || !name.All(Allowed))
            {
                error = $"'{Shown(name)}' has a character a parish name cannot have.";
                return false;
            }
            if (!clean.Contains(name, StringComparer.OrdinalIgnoreCase)) clean.Add(name);
        }
        if (clean.Count > MaxNames) { error = $"Enter up to {MaxNames} parishes."; return false; }
        stored = Canonical(string.Join(',', clean));
        return true;
    }

    public static bool Same(string? a, string? b) => string.Equals(Canonical(a), Canonical(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>The characters a name may hold; shared with the request builder.</summary>
    public static bool Allowed(char c) => char.IsLetterOrDigit(c) || c is ' ' or '.' or '-' or '\'';

    private static string CollapseSpaces(string? raw)
    {
        var text = new StringBuilder();
        foreach (var part in (raw ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) text.Append(text.Length == 0 ? "" : " ").Append(part);
        return text.ToString();
    }

    private static string Shown(string name) => name.Length <= 40 ? name : name[..40] + "...";
}
