namespace ListingSearch.Web.Listings;

/// <summary>The MLS office IDs a tenant has recorded as its own, kept as a comma list. Pure; no EF, no network (L10-R).</summary>
public static class OfficeIds
{
    public const int MaxIds = 5, MaxLength = 60;

    /// <summary>Splits a stored list on commas, trims, drops blanks.</summary>
    public static IReadOnlyList<string> Parse(string? stored) =>
        string.IsNullOrWhiteSpace(stored) ? [] : stored.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    /// <summary>Validates and normalizes IDs typed by an owner: trimmed, blanks dropped, duplicates removed ignoring case, order kept. Empty means none (<paramref name="stored"/> null).</summary>
    public static bool TryNormalize(IEnumerable<string?> ids, out string? stored, out string error)
    {
        stored = null; error = "";
        var clean = new List<string>();
        foreach (var raw in ids)
        {
            var id = (raw ?? "").Trim();
            if (id.Length == 0) continue;
            if (id.Length > MaxLength || !id.All(Allowed))
            {
                error = $"'{Shown(id)}' has a character an office ID cannot have.";
                return false;
            }
            if (!clean.Contains(id, StringComparer.OrdinalIgnoreCase)) clean.Add(id);
        }
        if (clean.Count > MaxIds) { error = $"Enter up to {MaxIds} office IDs."; return false; }
        stored = clean.Count == 0 ? null : string.Join(',', clean);
        return true;
    }

    /// <summary>The characters an office ID may hold.</summary>
    public static bool Allowed(char c) => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.';

    private static string Shown(string id) => id.Length <= 40 ? id : id[..40] + "...";
}
