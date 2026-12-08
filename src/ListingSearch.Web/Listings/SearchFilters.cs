using ListingSearch.Contract;

namespace ListingSearch.Web.Listings;

/// <summary>A filter the filter bar has no control for, shown as a removable chip and carried through the form as a hidden field.</summary>
public sealed record FilterChip(string Label, SearchQuery Cleared);

/// <summary>Labels and the carried-filter logic for the search filter bar.</summary>
public static class SearchFilters
{
    public static readonly IReadOnlyDictionary<string, string> TypeLabels = new Dictionary<string, string>
    {
        ["house"] = "House", ["condo"] = "Condo", ["townhouse"] = "Townhouse", ["multi"] = "Multi-family",
        ["land"] = "Land", ["mobile"] = "Mobile home", ["commercial"] = "Commercial", ["rental"] = "Rental"
    };

    public static readonly IReadOnlyDictionary<string, string> SortLabels = new Dictionary<string, string>
    {
        ["newest"] = "Newest", ["price-asc"] = "Price, low to high", ["price-desc"] = "Price, high to low", ["sqft-desc"] = "Largest home",
        ["beds-desc"] = "Most bedrooms", ["updated"] = "Recently updated", ["lot-desc"] = "Largest lot", ["year-desc"] = "Newest construction"
    };

    private static readonly IReadOnlyDictionary<string, string> StatusLabels = new Dictionary<string, string>
    {
        ["active"] = "Active", ["pending"] = "Pending", ["sold"] = "Sold", ["coming"] = "Coming soon"
    };

    /// <summary>True when the bar shows the city as a control (zero or one city); several cities become a chip.</summary>
    public static bool CityInBar(SearchQuery q) => q.City.Count <= 1;

    public static bool TypeInBar(SearchQuery q) => q.Type.Count <= 1;

    /// <summary>Chips for every active filter the bar has no control for.</summary>
    public static IReadOnlyList<FilterChip> Chips(SearchQuery q)
    {
        var chips = new List<FilterChip>();
        void Add(string label, SearchQuery cleared) => chips.Add(new FilterChip(label, cleared with { Page = 1 }));

        if (!CityInBar(q)) Add("City: " + string.Join(", ", q.City), q with { City = [] });
        if (q.Zip.Count > 0) Add("ZIP: " + string.Join(", ", q.Zip), q with { Zip = [] });
        if (q.Subdivision.Count > 0) Add("Subdivision: " + string.Join(", ", q.Subdivision), q with { Subdivision = [] });
        if (q.Parish.Count > 0) Add("Parish: " + string.Join(", ", q.Parish), q with { Parish = [] });
        if (!TypeInBar(q)) Add("Type: " + string.Join(", ", q.Type.Select(t => TypeLabels[t])), q with { Type = [] });
        if (!(q.Status.Count == 1 && q.Status[0] == "active")) Add("Status: " + string.Join(", ", q.Status.Select(s => StatusLabels[s])), q with { Status = ["active"] });
        if (q.MinSqft is not null || q.MaxSqft is not null) Add("Square feet: " + Range(q.MinSqft, q.MaxSqft, v => ListingText.Number(v)), q with { MinSqft = null, MaxSqft = null });
        if (q.MinLot is not null || q.MaxLot is not null) Add("Lot (acres): " + Range(q.MinLot, q.MaxLot, ListingText.Acres), q with { MinLot = null, MaxLot = null });
        if (q.MinYear is not null || q.MaxYear is not null) Add("Year built: " + Range(q.MinYear, q.MaxYear, v => v.ToString()), q with { MinYear = null, MaxYear = null });
        if (q.Stories is { } stories) Add($"Stories: {stories}+", q with { Stories = null });
        if (q.Garage is { } garage) Add($"Garage: {garage}+", q with { Garage = null });
        if (q.Features.Count > 0) Add("Features: " + string.Join(", ", q.Features.Select(f => char.ToUpperInvariant(f[0]) + f[1..])), q with { Features = [] });
        if (q.Open) Add("Open houses", q with { Open = false });
        if (q.Days is { } days) Add($"Listed in the last {days} days", q with { Days = null });
        if (q.Reduced) Add("Price reduced", q with { Reduced = false });
        if (q.Ours) Add("Our listings", q with { Ours = false });
        if (q.Bbox is not null) Add("Map area", q with { Bbox = null });
        return chips;
    }

    /// <summary>The filters that travel through the form as hidden fields because the bar has no control for them (and the grid view choice).</summary>
    public static IReadOnlyList<(string Name, string Value)> HiddenFields(SearchQuery q)
    {
        var carried = new SearchQuery
        {
            City = CityInBar(q) ? [] : q.City, Zip = q.Zip, Subdivision = q.Subdivision, Parish = q.Parish,
            Type = TypeInBar(q) ? [] : q.Type, Status = q.Status,
            MinSqft = q.MinSqft, MaxSqft = q.MaxSqft, MinLot = q.MinLot, MaxLot = q.MaxLot, MinYear = q.MinYear, MaxYear = q.MaxYear,
            Stories = q.Stories, Garage = q.Garage, Features = q.Features, Open = q.Open, Days = q.Days, Reduced = q.Reduced, Ours = q.Ours, Bbox = q.Bbox,
            View = q.View
        };
        return carried.ToFormFields().ToList();
    }

    private static string Range<T>(T? min, T? max, Func<T, string> format) where T : struct =>
        (min, max) switch
        {
            ({ } a, { } b) => format(a) + " to " + format(b),
            ({ } a, null) => format(a) + " or more",
            (null, { } b) => "up to " + format(b),
            _ => ""
        };
}
