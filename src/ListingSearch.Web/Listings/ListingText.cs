using System.Globalization;

namespace ListingSearch.Web.Listings;

/// <summary>Display text for listing values: US formats, blank parts left out.</summary>
public static class ListingText
{
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");

    public static string Price(decimal price) => price.ToString("C0", Us);

    /// <summary>A commercial lease priced below this with no stated frequency is read as a rate per square foot (L10-R 2.6).</summary>
    public const decimal PerSqFtBelow = 100m;

    /// <summary>
    /// The price as visitors read it. A sale is the plain price. A rental follows what the feed says about how it is quoted (<paramref name="leaseFrequency"/>):
    /// "$27,600/yr", "$23/sq ft/yr"; with no frequency a residential rental is "/mo" and a small commercial figure is read as a per-square-foot rate; a frequency
    /// that is not recognized gets no suffix, so nothing is claimed that the feed did not say.
    /// </summary>
    public static string DisplayPrice(decimal price, bool rental, string? propertyType = null, string? leaseFrequency = null)
    {
        if (!rental) return Price(price);
        var f = (leaseFrequency ?? "").Trim().ToLowerInvariant();
        var period = f.Contains("year") || f.Contains("annual") || f.Contains("yr") ? "/yr"
            : f.Contains("month") || f.Contains("/mo") ? "/mo"
            : f.Contains("week") ? "/wk"
            : f.Contains("day") || f.Contains("dai") || f.Contains("night") ? "/day"
            : "";
        var statedSqFt = f.Contains("sq") || f.Contains("sf") || f.Contains("foot");
        var guessedSqFt = !statedSqFt && (propertyType ?? "").Contains("commercial", StringComparison.OrdinalIgnoreCase) && price < PerSqFtBelow;
        var rate = price == decimal.Truncate(price) ? price.ToString("C0", Us) : price.ToString("C2", Us);
        if (statedSqFt) return rate + "/sq ft" + period;
        if (guessedSqFt) return rate + "/sq ft" + (period == "/yr" ? "/yr" : "");
        if (period.Length > 0) return Price(price) + period;
        return f.Length == 0 ? Price(price) + "/mo" : Price(price);
    }

    public static string Number(int value) => value.ToString("N0", Us);
    public static string Acres(decimal value) => value.ToString("0.##", Us);
    public static string Baths(decimal value) => value.ToString("0.#", Us);

    public static string? Street(string? number, string? street, string? unit, string? unparsed)
    {
        var line = string.Join(" ", new[] { number, street }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (line.Length == 0) return string.IsNullOrWhiteSpace(unparsed) ? null : unparsed.Trim();
        return string.IsNullOrWhiteSpace(unit) ? line : line + ", " + unit.Trim();
    }

    public static string? CityLine(string? city, string? state, string? postal)
    {
        var region = string.Join(" ", new[] { state, postal }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var line = string.Join(", ", new[] { city, region }.Where(s => !string.IsNullOrWhiteSpace(s)));
        return line.Length == 0 ? null : line;
    }

    private static readonly TimeZoneInfo Central = FindCentral();

    private static TimeZoneInfo FindCentral()
    {
        foreach (var id in new[] { "America/Chicago", "Central Standard Time" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch (TimeZoneNotFoundException) { }
            catch (InvalidTimeZoneException) { }
        }
        return TimeZoneInfo.Utc;
    }

    /// <summary>An open house as visitors read it, in Central time: "Saturday, Dec 12, 11:00 AM to 1:00 PM".</summary>
    public static string When(DateTime startUtc, DateTime endUtc)
    {
        var start = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(startUtc, DateTimeKind.Utc), Central);
        var end = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(endUtc, DateTimeKind.Utc), Central);
        var day = start.ToString("dddd, MMM d", Us);
        var times = start.ToString("h:mm tt", Us) + " to " + end.ToString("h:mm tt", Us);
        return start.Date == end.Date ? $"{day}, {times}" : $"{day} {start.ToString("h:mm tt", Us)} to {end.ToString("dddd, MMM d", Us)} {end.ToString("h:mm tt", Us)}";
    }

    /// <summary>A moment in Central time for "last updated" lines: "Dec 8, 2026, 3:15 PM CST".</summary>
    public static string Updated(DateTime utc)
    {
        var instant = DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        var local = TimeZoneInfo.ConvertTimeFromUtc(instant, Central);
        var zone = Central == TimeZoneInfo.Utc ? "UTC" : Central.IsDaylightSavingTime(local) ? "CDT" : "CST";
        return local.ToString("MMM d, yyyy, h:mm tt", Us) + " " + zone;
    }

    /// <summary>The calendar year in Central time, for the <c>{Year}</c> disclaimer token.</summary>
    public static int CentralYear(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Central).Year;

    /// <summary>The OpenStreetMap link for a point; coordinates are formatted with a point whatever the server's culture.</summary>
    public static string MapLink(double latitude, double longitude)
    {
        var lat = latitude.ToString("0.#####", CultureInfo.InvariantCulture);
        var lon = longitude.ToString("0.#####", CultureInfo.InvariantCulture);
        return $"https://www.openstreetmap.org/?mlat={lat}&mlon={lon}#map=16/{lat}/{lon}";
    }

    /// <summary>The OpenStreetMap embed address for a point: a small box around it with a marker; coordinates use a point whatever the server's culture.</summary>
    public static string MapEmbedUrl(double latitude, double longitude)
    {
        static string F(double v) => v.ToString("0.#####", CultureInfo.InvariantCulture);
        var bbox = $"{F(longitude - 0.01)},{F(latitude - 0.006)},{F(longitude + 0.01)},{F(latitude + 0.006)}";
        return $"https://www.openstreetmap.org/export/embed.html?bbox={bbox}&layer=mapnik&marker={F(latitude)},{F(longitude)}";
    }

    /// <summary>The origin (<c>https://host</c>) of a photo kept on another site, for a preconnect hint; null for a local or non-https address.</summary>
    public static string? PhotoOrigin(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0 ? "https://" + uri.Authority : null;
}
