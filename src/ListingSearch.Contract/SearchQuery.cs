using System.Globalization;
using System.Text;

namespace ListingSearch.Contract;

/// <summary>A west, south, east, north rectangle in degrees (contract parameter <c>bbox</c>).</summary>
public sealed record BoundingBox(double West, double South, double East, double North);

/// <summary>
/// The listing search query exactly as <c>SEARCH_URL_CONTRACT.md</c> section 4 defines it: parsed from a raw query string, clamped, serialized in the canonical
/// form of section 5. This is the only code that reads or writes the search parameters (LS 4). A query never fails to parse: unknown parameters are ignored,
/// out-of-range values are clamped, inverted ranges are swapped, empty values are absent.
/// </summary>
public sealed record SearchQuery
{
    public const int PageSize = 24;
    public const int MaxReturnUrlLength = 2000;

    public static readonly IReadOnlyList<string> TypeValues = ["house", "condo", "townhouse", "multi", "land", "mobile", "commercial", "rental"];
    public static readonly IReadOnlyList<string> StatusValues = ["active", "pending", "sold", "coming"];
    public static readonly IReadOnlyList<string> FeatureValues = ["waterfront", "pool", "new", "fenced", "elevated"];
    public static readonly IReadOnlyList<string> SortValues = ["newest", "price-asc", "price-desc", "sqft-desc", "beds-desc", "updated", "lot-desc", "year-desc"];
    public static readonly IReadOnlyList<string> ViewValues = ["list", "grid", "map"];

    // Limits applied when parsing (the contract says "clamped" without naming the limits).
    private const long LimitPrice = 1_000_000_000;
    private const int LimitRooms = 20, LimitSqft = 100_000, LimitStories = 10, LimitGarage = 10, LimitDays = 3650, LimitPage = 10_000, LimitYearLow = 1700, LimitYearHigh = 2100;
    private const decimal LimitLot = 100_000m;
    private const int MaxTextLength = 200, MaxListItems = 20, MaxListItemLength = 100;

    public string? Q { get; init; }
    public IReadOnlyList<string> City { get; init; } = [];
    public IReadOnlyList<string> Zip { get; init; } = [];
    public IReadOnlyList<string> Subdivision { get; init; } = [];
    public IReadOnlyList<string> Parish { get; init; } = [];
    public long? MinPrice { get; init; }
    public long? MaxPrice { get; init; }
    public int? Beds { get; init; }
    public decimal? Baths { get; init; }
    public IReadOnlyList<string> Type { get; init; } = [];
    /// <summary>Never empty: <c>active</c> is the default.</summary>
    public IReadOnlyList<string> Status { get; init; } = ["active"];
    public int? MinSqft { get; init; }
    public int? MaxSqft { get; init; }
    public decimal? MinLot { get; init; }
    public decimal? MaxLot { get; init; }
    public int? MinYear { get; init; }
    public int? MaxYear { get; init; }
    public int? Stories { get; init; }
    public int? Garage { get; init; }
    public IReadOnlyList<string> Features { get; init; } = [];
    public bool Open { get; init; }
    public int? Days { get; init; }
    public bool Reduced { get; init; }
    public bool Ours { get; init; }
    public BoundingBox? Bbox { get; init; }
    public string Sort { get; init; } = "newest";
    public string View { get; init; } = "list";
    public int Page { get; init; } = 1;
    public string? Account { get; init; }
    public string? ReturnUrl { get; init; }

    /// <summary>True when any filter (not sort, view, page, account or return link) is set.</summary>
    public bool HasFilters => !string.IsNullOrEmpty(Q) || City.Count + Zip.Count + Subdivision.Count + Parish.Count + Type.Count + Features.Count > 0
        || MinPrice is not null || MaxPrice is not null || Beds is not null || Baths is not null || !IsDefaultStatus(Status)
        || MinSqft is not null || MaxSqft is not null || MinLot is not null || MaxLot is not null || MinYear is not null || MaxYear is not null
        || Stories is not null || Garage is not null || Open || Days is not null || Reduced || Ours || Bbox is not null;

    // ---- Parsing ----

    /// <summary>Parses a raw query string (with or without the leading <c>?</c>). The raw form is needed because a literal comma separates list items while <c>%2C</c> is part of a value.</summary>
    public static SearchQuery Parse(string? queryString)
    {
        var raw = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in (queryString ?? "").TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            var name = Decode(eq < 0 ? part : part[..eq]);
            var value = eq < 0 ? "" : part[(eq + 1)..];
            if (value.Length > 0 && !raw.ContainsKey(name)) raw[name] = value;   // the first non-empty occurrence wins
        }
        return FromRaw(raw);
    }

    private static SearchQuery FromRaw(Dictionary<string, string> raw)
    {
        string? Text(string name) => raw.TryGetValue(name, out var v) ? Clean(Decode(v), MaxTextLength) : null;
        IReadOnlyList<string> TextList(string name) => raw.TryGetValue(name, out var v)
            ? v.Split(',').Select(x => Clean(Decode(x), MaxListItemLength)).Where(x => x is not null).Select(x => x!).Take(MaxListItems).ToList()
            : [];
        IReadOnlyList<string> Enum(string name, IReadOnlyList<string> allowed)
        {
            if (!raw.TryGetValue(name, out var v)) return [];
            var given = v.Split(',').Select(x => Decode(x).Trim().ToLowerInvariant()).ToHashSet();
            return allowed.Where(given.Contains).ToList();
        }
        string Choice(string name, IReadOnlyList<string> allowed, string fallback)
        {
            var v = Text(name)?.ToLowerInvariant();
            return v is not null && allowed.Contains(v) ? v : fallback;
        }
        decimal? Number(string name, decimal min, decimal max)
        {
            if (!raw.TryGetValue(name, out var v)) return null;
            if (!decimal.TryParse(Decode(v).Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var n)) return null;
            return Math.Clamp(n, min, max);
        }
        long? Whole(string name, long min, long max) => Number(name, min, max) is { } n ? (long)Math.Floor(n) : null;
        bool Flag(string name) => raw.TryGetValue(name, out var v) && Decode(v).Trim() == "1";

        var status = Enum("status", StatusValues);
        var (minPrice, maxPrice) = Ordered(Whole("minPrice", 0, LimitPrice), Whole("maxPrice", 0, LimitPrice));
        var (minSqft, maxSqft) = Ordered(Whole("minSqft", 0, LimitSqft), Whole("maxSqft", 0, LimitSqft));
        var (minLot, maxLot) = Ordered(Rounded(Number("minLot", 0, LimitLot), 4), Rounded(Number("maxLot", 0, LimitLot), 4));
        var (minYear, maxYear) = Ordered(Whole("minYear", LimitYearLow, LimitYearHigh), Whole("maxYear", LimitYearLow, LimitYearHigh));

        return new SearchQuery
        {
            Q = Text("q"),
            City = TextList("city"), Zip = TextList("zip"), Subdivision = TextList("subdivision"), Parish = TextList("parish"),
            MinPrice = minPrice, MaxPrice = maxPrice,
            Beds = Whole("beds", 0, LimitRooms) is { } beds ? (int)beds : null,
            Baths = Rounded(Number("baths", 0, LimitRooms), 1),
            Type = Enum("type", TypeValues),
            Status = status.Count == 0 ? ["active"] : status,
            MinSqft = (int?)minSqft, MaxSqft = (int?)maxSqft, MinLot = minLot, MaxLot = maxLot, MinYear = (int?)minYear, MaxYear = (int?)maxYear,
            Stories = Whole("stories", 0, LimitStories) is { } stories ? (int)stories : null,
            Garage = Whole("garage", 0, LimitGarage) is { } garage ? (int)garage : null,
            Features = Enum("features", FeatureValues),
            Open = Flag("open"),
            Days = Whole("days", 1, LimitDays) is { } days ? (int)days : null,
            Reduced = Flag("reduced"),
            Ours = Flag("ours"),
            Bbox = ParseBbox(raw.TryGetValue("bbox", out var bbox) ? Decode(bbox) : null),
            Sort = Choice("sort", SortValues, "newest"),
            View = Choice("view", ViewValues, "list"),
            Page = (int)(Whole("page", 1, LimitPage) ?? 1),
            Account = ParseAccount(Text("account")),
            ReturnUrl = ParseReturnUrl(raw.TryGetValue("returnUrl", out var ret) ? Decode(ret) : null)
        };
    }

    private static decimal? Rounded(decimal? value, int places) => value is null ? null : Math.Round(value.Value, places, MidpointRounding.AwayFromZero);

    private static (T? Low, T? High) Ordered<T>(T? a, T? b) where T : struct, IComparable<T> =>
        a is { } x && b is { } y && x.CompareTo(y) > 0 ? (b, a) : (a, b);

    private static BoundingBox? ParseBbox(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Split(',');
        if (parts.Length != 4) return null;
        var n = new double[4];
        for (var i = 0; i < 4; i++)
            if (!double.TryParse(parts[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out n[i]) || !double.IsFinite(n[i])) return null;
        double Lat(double v) => Math.Round(Math.Clamp(v, -90, 90), 6);
        double Lon(double v) => Math.Round(Math.Clamp(v, -180, 180), 6);
        var (south, north) = Lat(n[1]) <= Lat(n[3]) ? (Lat(n[1]), Lat(n[3])) : (Lat(n[3]), Lat(n[1]));
        return new BoundingBox(Lon(n[0]), south, Lon(n[2]), north);
    }

    /// <summary>The platform-host account key: a short lower-case tenant key; anything else is dropped.</summary>
    private static string? ParseAccount(string? value)
    {
        var key = value?.Trim().ToLowerInvariant();
        return key is { Length: > 0 and <= 64 } && key.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_') ? key : null;
    }

    /// <summary>Only an absolute https URL of reasonable length without control characters is carried; the host rules belong to the back-to-site slice (L6).</summary>
    private static string? ParseReturnUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaxReturnUrlLength || value.Any(char.IsControl)) return null;
        return Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && !string.IsNullOrEmpty(uri.Host) ? value.Trim() : null;
    }

    private static string? Clean(string value, int max)
    {
        var text = new string(value.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (text.Length > max) text = text[..max].TrimEnd();
        return text.Length == 0 ? null : text;
    }

    /// <summary>Percent-decoding as an HTML form sends it: <c>+</c> is a space. (The canonical form never emits <c>+</c>.)</summary>
    private static string Decode(string value)
    {
        try { return Uri.UnescapeDataString(value.Replace('+', ' ')); }
        catch (UriFormatException) { return value; }
    }

    // ---- Serialization ----

    private static bool IsDefaultStatus(IReadOnlyList<string> status) => status.Count == 0 || status.Count == 1 && status[0] == "active";

    /// <summary>The canonical query string (section 5), without the leading <c>?</c>. Empty when no parameter remains.</summary>
    public string ToQueryString() => string.Join("&", ToPairs().Select(p => p.Name + "=" + p.EncodedValue));

    /// <summary>The canonical parameters in order, each with its percent-encoded value (list commas literal).</summary>
    public IEnumerable<(string Name, string EncodedValue)> ToPairs() =>
        Fields().Select(f => (f.Name, string.Join(",", f.Items.Select(Uri.EscapeDataString))));

    /// <summary>The canonical parameters in order with unencoded values (list items joined by a comma), for filling hidden form fields.</summary>
    public IEnumerable<(string Name, string Value)> ToFormFields() => Fields().Select(f => (f.Name, string.Join(",", f.Items)));

    private IEnumerable<(string Name, string[] Items)> Fields()
    {
        static string N(decimal v) => v.ToString("0.####", CultureInfo.InvariantCulture);
        static string D(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);
        static string I(long v) => v.ToString(CultureInfo.InvariantCulture);

        if (!string.IsNullOrEmpty(Q)) yield return ("q", [Q]);
        if (City.Count > 0) yield return ("city", City.ToArray());
        if (Zip.Count > 0) yield return ("zip", Zip.ToArray());
        if (Subdivision.Count > 0) yield return ("subdivision", Subdivision.ToArray());
        if (Parish.Count > 0) yield return ("parish", Parish.ToArray());
        if (MinPrice is { } minPrice) yield return ("minPrice", [I(minPrice)]);
        if (MaxPrice is { } maxPrice) yield return ("maxPrice", [I(maxPrice)]);
        if (Beds is { } beds) yield return ("beds", [I(beds)]);
        if (Baths is { } baths) yield return ("baths", [N(baths)]);
        if (Type.Count > 0) yield return ("type", TypeValues.Where(Type.Contains).ToArray());
        if (!IsDefaultStatus(Status)) yield return ("status", StatusValues.Where(Status.Contains).ToArray());
        if (MinSqft is { } minSqft) yield return ("minSqft", [I(minSqft)]);
        if (MaxSqft is { } maxSqft) yield return ("maxSqft", [I(maxSqft)]);
        if (MinLot is { } minLot) yield return ("minLot", [N(minLot)]);
        if (MaxLot is { } maxLot) yield return ("maxLot", [N(maxLot)]);
        if (MinYear is { } minYear) yield return ("minYear", [I(minYear)]);
        if (MaxYear is { } maxYear) yield return ("maxYear", [I(maxYear)]);
        if (Stories is { } stories) yield return ("stories", [I(stories)]);
        if (Garage is { } garage) yield return ("garage", [I(garage)]);
        if (Features.Count > 0) yield return ("features", FeatureValues.Where(Features.Contains).ToArray());
        if (Open) yield return ("open", ["1"]);
        if (Days is { } days) yield return ("days", [I(days)]);
        if (Reduced) yield return ("reduced", ["1"]);
        if (Ours) yield return ("ours", ["1"]);
        // A bounding box is four numbers separated by literal commas.
        if (Bbox is { } b) yield return ("bbox", [D(b.West), D(b.South), D(b.East), D(b.North)]);
        if (Sort != "newest") yield return ("sort", [Sort]);
        if (View != "list") yield return ("view", [View]);
        if (Page > 1) yield return ("page", [I(Page)]);
        if (!string.IsNullOrEmpty(Account)) yield return ("account", [Account]);
        if (!string.IsNullOrEmpty(ReturnUrl)) yield return ("returnUrl", [ReturnUrl]);
    }

    /// <summary>The path plus <c>?query</c> when anything remains (vectors 1 and 2).</summary>
    public string ToRelativeUrl(string path = "/search")
    {
        var query = ToQueryString();
        return query.Length == 0 ? path : path + "?" + query;
    }
}
