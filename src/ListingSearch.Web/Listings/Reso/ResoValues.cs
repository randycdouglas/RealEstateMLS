using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ListingSearch.Web.Listings.Reso;

/// <summary>
/// Reads RESO JSON values defensively: a masked value (LS 5.5) or one of the wrong type is simply absent, never an exception. Pure.
/// </summary>
internal static partial class ResoValues
{
    [GeneratedRegex(@"(Z|[+-]\d{2}:?\d{2})$", RegexOptions.IgnoreCase)]
    private static partial Regex OffsetSuffix();

    private static bool TryGet(JsonElement o, string name, out JsonElement value)
    {
        value = default;
        return o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out value) && value.ValueKind != JsonValueKind.Null && value.ValueKind != JsonValueKind.Undefined;
    }

    /// <summary>Trimmed text, or null when absent, blank or masked. Numbers and booleans read as their text.</summary>
    public static string? Text(ResoVendorProfile profile, JsonElement o, string name, int maxLength = int.MaxValue)
    {
        if (!TryGet(o, name, out var v)) return null;
        var text = v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null
        };
        text = text?.Trim();
        if (string.IsNullOrEmpty(text) || profile.IsMasked(text)) return null;
        return text.Length <= maxLength ? text : text[..maxLength];
    }

    /// <summary>Whether the field is present as a masked string (asterisks), as opposed to simply absent.</summary>
    public static bool IsMaskedField(ResoVendorProfile profile, JsonElement o, string name) =>
        TryGet(o, name, out var v) && v.ValueKind == JsonValueKind.String && profile.IsMasked(v.GetString());

    public static decimal? Decimal(ResoVendorProfile profile, JsonElement o, string name)
    {
        if (!TryGet(o, name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number) return v.TryGetDecimal(out var d) ? d : null;
        var text = Text(profile, o, name);
        return text is not null && decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
    }

    public static double? Double(ResoVendorProfile profile, JsonElement o, string name)
    {
        if (!TryGet(o, name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number) return v.TryGetDouble(out var d) ? d : null;
        var text = Text(profile, o, name);
        return text is not null && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
    }

    /// <summary>A whole number; a fractional value is rounded (a feed may send 2.0 for two garage spaces).</summary>
    public static int? Int(ResoVendorProfile profile, JsonElement o, string name) =>
        Double(profile, o, name) is { } d && !double.IsNaN(d) && Math.Abs(d) < int.MaxValue ? (int)Math.Round(d, MidpointRounding.AwayFromZero) : null;

    public static bool? Bool(ResoVendorProfile profile, JsonElement o, string name)
    {
        if (!TryGet(o, name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.True) return true;
        if (v.ValueKind == JsonValueKind.False) return false;
        return Text(profile, o, name)?.ToLowerInvariant() switch
        {
            "true" or "yes" or "y" or "1" => true,
            "false" or "no" or "n" or "0" => false,
            _ => null
        };
    }

    /// <summary>A calendar date or an instant, as UTC. Text without an offset is read as UTC (the feed's timestamps are UTC, LS 5.5).</summary>
    public static DateTime? Utc(ResoVendorProfile profile, JsonElement o, string name)
    {
        var text = Text(profile, o, name);
        if (text is null) return null;
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed)
            ? DateTime.SpecifyKind(parsed.UtcDateTime, DateTimeKind.Utc) : null;
    }

    /// <summary>
    /// An open-house time as UTC: a value with an offset or Z is exact; a value without one is local time in <paramref name="zone"/> (LS 5.5, "confirm field names and whether times are UTC or local").
    /// A time of day alone is combined with <paramref name="date"/>.
    /// </summary>
    public static DateTime? LocalOrExact(ResoVendorProfile profile, JsonElement o, string name, DateTime? date, TimeZoneInfo zone)
    {
        var text = Text(profile, o, name);
        if (text is null) return null;
        if (OffsetSuffix().IsMatch(text) && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var exact))
            return DateTime.SpecifyKind(exact.UtcDateTime, DateTimeKind.Utc);
        DateTime local;
        if (TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var timeOfDay) && !text.Contains('-') && date is { } day) local = day.Date + timeOfDay;
        else if (!DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out local)) return null;
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        return DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeToUtc(local, zone), DateTimeKind.Utc);
    }

    public static TimeZoneInfo Zone(string id)
    {
        foreach (var candidate in new[] { id, "Central Standard Time" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(candidate); }
            catch (TimeZoneNotFoundException) { }
            catch (InvalidTimeZoneException) { }
        }
        return TimeZoneInfo.Utc;
    }
}
