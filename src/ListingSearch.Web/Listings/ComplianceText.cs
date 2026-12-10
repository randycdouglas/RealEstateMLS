namespace ListingSearch.Web.Listings;

/// <summary>Pure text rules of the compliance footer (LS 8): disclaimer tokens, the last-updated line, the sold-window cutoff. Unit tested.</summary>
public static class ComplianceText
{
    /// <summary>Replaces <c>{MlsName}</c>, <c>{Year}</c>, <c>{LastUpdated}</c> and <c>{BrokerageName}</c>; any other brace text is left as written.</summary>
    public static string Substitute(string text, string mlsName, string brokerageName, DateTime? lastSuccessfulSyncUtc, DateTime nowUtc) => text
        .Replace("{MlsName}", mlsName, StringComparison.Ordinal)
        .Replace("{BrokerageName}", brokerageName, StringComparison.Ordinal)
        .Replace("{Year}", ListingText.CentralYear(nowUtc).ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
        .Replace("{LastUpdated}", lastSuccessfulSyncUtc is { } t ? ListingText.Updated(t) : "", StringComparison.Ordinal);

    /// <summary>The disclaimer as paragraphs: one per non-blank line.</summary>
    public static IReadOnlyList<string> Paragraphs(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}
