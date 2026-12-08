using System.Globalization;

namespace ListingSearch.Web.Listings;

/// <summary>Display text for listing values: US formats, blank parts left out.</summary>
public static class ListingText
{
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");

    public static string Price(decimal price) => price.ToString("C0", Us);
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
}
