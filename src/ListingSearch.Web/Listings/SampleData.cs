using System.Globalization;
using System.Text.Json;

namespace ListingSearch.Web.Listings;

/// <summary>A sample community: a real city, ZIP and parish with a bounding box its fictional listings are placed in.</summary>
public sealed record SampleCommunity(string City, string PostalCode, string Parish, double South, double North, double West, double East, int Weight);

/// <summary>
/// The sample data set (LS 5.4): a pure function of (fixed seed, UTC day number). Every day three listings appear, three leave (each lives exactly
/// <see cref="LifetimeDays"/> days, so there are always 300), about five change price and about three change status. Streets, offices and agents are
/// fictional; every listing number starts with <c>SAMPLE-</c>.
/// </summary>
public static class SampleData
{
    public const int LifetimeDays = 100;
    public const int BirthsPerDay = 3;
    public const string OfficeOneId = "SAMPLE-OFFICE-1";
    public static readonly DateOnly Epoch = new(2026, 1, 1);

    public static readonly IReadOnlyList<SampleCommunity> Communities =
    [
        new("Houma", "70360", "Terrebonne", 29.55, 29.62, -90.76, -90.66, 5),
        new("Bayou Cane", "70360", "Terrebonne", 29.60, 29.66, -90.78, -90.72, 3),
        new("Gray", "70359", "Terrebonne", 29.67, 29.72, -90.80, -90.75, 2),
        new("Schriever", "70395", "Terrebonne", 29.71, 29.76, -90.83, -90.78, 2),
        new("Bourg", "70343", "Terrebonne", 29.55, 29.58, -90.62, -90.57, 1),
        new("Chauvin", "70344", "Terrebonne", 29.43, 29.47, -90.62, -90.58, 1),
        new("Thibodaux", "70301", "Lafourche", 29.78, 29.83, -90.84, -90.78, 3),
        new("Raceland", "70394", "Lafourche", 29.71, 29.74, -90.62, -90.58, 1),
        new("Lockport", "70374", "Lafourche", 29.62, 29.66, -90.56, -90.52, 1)
    ];

    private static readonly string[] Streets =
    [
        "Tallow Reed Ln", "Bellrush Dr", "Pelican Quay Ct", "Marlow Bend Rd", "Cattail Row", "Ibis Hollow Dr", "Sugar Wren Way", "Egret Pointe Blvd",
        "Quillfeather Ln", "Marigold Reach", "Heron Mill Rd", "Cypress Tern Ct", "Lantern Moss Dr", "Brackish Run", "Oyster Glass Ave", "Magpie Cove Rd",
        "Silt Bank Ln", "Rosemallow Dr", "Kingfisher Bend", "Whistling Duck Way", "Driftcane Rd", "Gar Creek Ln", "Pirogue Landing", "Spoonbill Terrace"
    ];

    private static readonly string[] Subdivisions =
    [
        "Sample Oaks", "Sample Bayou Estates", "Sample Cane Fields", "Sample Egret Landing", "Sample Pointe", "Sample Meadows", "Sample Cypress Bend", "Sample Gardens"
    ];

    private static readonly (string Id, string Name, string Phone)[] Offices =
    [
        (OfficeOneId, "Sample Bayou Realty", "555-0101"),
        ("SAMPLE-OFFICE-2", "Sample Gulf Coast Properties", "555-0102"),
        ("SAMPLE-OFFICE-3", "Sample Cypress Realty Group", "555-0103"),
        ("SAMPLE-OFFICE-4", "Sample Delta Homes", "555-0104")
    ];

    private static readonly string[] AgentFirst = ["Alex", "Jordan", "Casey", "Morgan", "Riley", "Avery", "Quinn", "Taylor"];
    private static readonly string[] AgentLast = ["Samplewood", "Testerman", "Placeholder", "Exampleton", "Mockridge", "Demoux"];

    /// <summary>The 24 placeholder photos: six scenes in four tints, written by scripts/make-sample-photos.ps1.</summary>
    public static readonly IReadOnlyList<string> PhotoNames = BuildPhotoNames();

    private static string[] BuildPhotoNames()
    {
        string[] scenes = ["house-01", "house-02", "house-03", "house-04", "lot", "camp"];
        string[] tints = ["a", "b", "c", "d"];
        return scenes.SelectMany(s => tints.Select(t => $"{s}-{t}")).ToArray();
    }

    public static string PhotoUrl(string name) => $"/sample/{name}.svg";

    public static int DayNumber(DateTime utc) => Math.Max(0, DateOnly.FromDateTime(utc).DayNumber - Epoch.DayNumber);

    public static DateTime DayStart(int dayNumber) => Epoch.AddDays(dayNumber).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

    public static string ListingNumber(int index) => "SAMPLE-" + (index + 100000).ToString("D6", CultureInfo.InvariantCulture);

    public static string ListingKey(int index) => "SAMPLE-KEY-" + (index + 100000).ToString("D6", CultureInfo.InvariantCulture);

    /// <summary>The listing indices alive on a day: exactly 300.</summary>
    public static IEnumerable<int> AliveIndices(int day)
    {
        for (var i = BirthsPerDay * (day - LifetimeDays + 1); i <= BirthsPerDay * day + BirthsPerDay - 1; i++) yield return i;
    }

    private static int Birth(int index) => (int)Math.Floor(index / (double)BirthsPerDay);

    // ---- deterministic randomness ----

    private static ulong Mix(ulong x)
    {
        x += 0x9E3779B97F4A7C15UL;
        x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
        x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
        return x ^ (x >> 31);
    }

    private static ulong Hash(long a, long b, int salt) => Mix(Mix((ulong)a ^ 0x5A17E5EEDUL) ^ Mix((ulong)b + (ulong)salt * 0x100000001B3UL));

    private sealed class Rng(ulong seed)
    {
        private ulong _state = seed;
        public double NextDouble() { _state = Mix(_state); return (_state >> 11) / (double)(1UL << 53); }
        public int Next(int minInclusive, int maxExclusive) => minInclusive + (int)(NextDouble() * (maxExclusive - minInclusive));
        public T Pick<T>(IReadOnlyList<T> items) => items[Next(0, items.Count)];
    }

    // ---- the data set ----

    /// <summary>Every listing alive on <paramref name="day"/>, as the feed would deliver it that day. Pure.</summary>
    public static IEnumerable<ListingRecord> Listings(int day) => AliveIndices(day).Select(i => Build(i, day));

    /// <summary>Upcoming open houses as of <paramref name="nowUtc"/>: the first Saturday on or after the day, and a week later for some listings.</summary>
    public static IEnumerable<OpenHouseRecord> OpenHouses(DateTime nowUtc)
    {
        var day = DayNumber(nowUtc);
        var today = Epoch.AddDays(day);
        var saturday = today.AddDays(((int)DayOfWeek.Saturday - (int)today.DayOfWeek + 7) % 7);
        foreach (var i in AliveIndices(day))
        {
            var h = Hash(i, 0, 40);
            if (h % 7 != 0) continue;
            var dates = new List<DateOnly> { saturday };
            if (h % 3 == 0) dates.Add(saturday.AddDays(7));
            foreach (var date in dates)
            {
                var start = date.ToDateTime(new TimeOnly(17, 0), DateTimeKind.Utc);
                var end = start.AddHours(2);
                if (end <= nowUtc) continue;
                yield return new OpenHouseRecord($"SAMPLE-OH-{ListingNumber(i)[7..]}-{date:yyyyMMdd}", ListingKey(i), start, end, "Sample open house. Not a real event.");
            }
        }
    }

    private static ListingRecord Build(int index, int day)
    {
        var rng = new Rng(Hash(index, 0, 1));
        var community = PickWeighted(rng);
        var bucket = rng.NextDouble();
        // house 67 %, land 9 %, condo 6 %, townhouse 6 %, multi 5 %, mobile 4 %, camp (a house on pilings) 3 %
        var kind = bucket < .67 ? "house" : bucket < .76 ? "land" : bucket < .82 ? "condo" : bucket < .88 ? "townhouse" : bucket < .93 ? "multi" : bucket < .97 ? "mobile" : "camp";
        var isLand = kind == "land";

        var street = rng.Pick(Streets);
        var number = rng.Next(100, 9999);
        var unit = kind == "condo" ? $"Unit {rng.Next(1, 9)}{(char)('A' + rng.Next(0, 4))}" : null;
        var lat = Math.Round(community.South + rng.NextDouble() * (community.North - community.South), 6);
        var lng = Math.Round(community.West + rng.NextDouble() * (community.East - community.West), 6);

        int? beds = null, full = null, half = null, area = null, stories = null, garage = null, year = null;
        decimal? baths = null;
        decimal lot;
        decimal basePrice;
        if (isLand)
        {
            lot = Math.Round((decimal)(0.25 + rng.NextDouble() * 7.5), 2);
            basePrice = Math.Round(lot * (decimal)(18000 + rng.NextDouble() * 22000) / 500) * 500;
        }
        else
        {
            beds = kind is "condo" ? rng.Next(1, 4) : kind == "mobile" ? rng.Next(2, 4) : rng.Next(2, 6);
            full = Math.Max(1, beds.Value - rng.Next(0, 2));
            half = rng.Next(0, 3) == 0 ? 1 : 0;
            baths = full + half * 0.5m;
            area = Math.Min(kind is "mobile" ? 1700 : 3500, beds.Value * (kind == "condo" ? 300 : 380) + rng.Next(kind == "condo" ? 250 : 300, 900));
            lot = kind is "condo" or "townhouse" ? 0.05m : Math.Round((decimal)(0.12 + rng.NextDouble() * 1.4), 2);
            stories = kind == "camp" ? 2 : rng.NextDouble() < .3 ? 2 : 1;
            garage = kind is "mobile" or "camp" ? 0 : rng.Next(0, 4);
            year = rng.Next(1955, 2026);
            var perSquareFoot = kind == "mobile" ? 55 : kind == "camp" ? 120 : 85 + rng.NextDouble() * 85;
            basePrice = Math.Round((decimal)(area.Value * perSquareFoot) / 500) * 500;
        }
        var waterfront = kind == "camp" || rng.NextDouble() < .08;
        var pool = !isLand && kind == "house" && rng.NextDouble() < .1;
        var newConstruction = !isLand && year >= 2024;

        // Price and status history, one deterministic roll per day since birth.
        var birth = Birth(index);
        var price = basePrice;
        var status = rng.NextDouble() < .85 ? "Active" : "Pending";
        var modifiedDay = birth;
        var modifiedKey = 0L;
        for (var d = birth + 1; d <= day; d++)
        {
            var priceRoll = Hash(index, d, 2);
            var statusRoll = Hash(index, d, 3);
            var changed = false;
            if (priceRoll % 60 == 0)
            {
                var next = Math.Max(500, Math.Round(price * (priceRoll / 60 % 10 < 7 ? 0.97m : 1.03m) / 500) * 500);
                changed = next != price;
                price = next;
            }
            if (statusRoll % 100 == 0)
            {
                status = status == "Active" ? "Pending" : "Active";
                changed = true;
            }
            if (changed) { modifiedDay = d; modifiedKey = d; }
        }
        // Every change carries a timestamp in the first hour of its day, so by 01:00 a day's changes are all in the past.
        var modified = DayStart(modifiedDay).AddSeconds(Hash(index, modifiedKey, 4) % 3600);

        var office = rng.NextDouble() < .033 ? Offices[0] : Offices[rng.Next(1, Offices.Length)];
        var agent = $"{rng.Pick(AgentFirst)} {rng.Pick(AgentLast)}";
        var subdivision = rng.NextDouble() < .6 ? rng.Pick(Subdivisions) : null;
        var listingNumber = ListingNumber(index);

        var (propertyType, subType) = kind switch
        {
            "land" => ("Land", "Residential Lot"),
            "condo" => ("Residential", "Condominium"),
            "townhouse" => ("Residential", "Townhouse"),
            "multi" => ("Residential Income", "Duplex"),
            "mobile" => ("Residential", "Manufactured Home"),
            _ => ("Residential", "Single Family Residence")
        };

        var details = JsonSerializer.Serialize(new Dictionary<string, string?>
        {
            ["Heating"] = isLand ? null : "Central",
            ["Cooling"] = isLand ? null : "Central Air",
            ["Flooring"] = isLand ? null : rng.Pick(new[] { "Tile", "Laminate", "Hardwood", "Carpet" }),
            ["Roof"] = isLand ? null : rng.Pick(new[] { "Shingle", "Metal", "Tile" }),
            ["ElementarySchool"] = "Sample Elementary",
            ["FloodZone"] = rng.Pick(new[] { "X", "AE", "A" }),
            ["Features"] = string.Join(",", new[] { waterfront ? "waterfront" : null, pool ? "pool" : null, newConstruction ? "new" : null, rng.NextDouble() < .3 ? "fenced" : null, kind == "camp" ? "elevated" : null }.Where(f => f is not null))
        });

        return new ListingRecord
        {
            ListingKey = ListingKey(index),
            ListingId = listingNumber,
            StandardStatus = status,
            PropertyType = propertyType,
            PropertySubType = subType,
            ListPrice = price,
            OriginalListPrice = basePrice,
            OnMarketDate = DayStart(birth),
            ModificationTimestamp = modified,
            StreetNumber = number.ToString(CultureInfo.InvariantCulture),
            StreetName = street,
            UnitNumber = unit,
            UnparsedAddress = $"{number} {street}{(unit is null ? "" : " " + unit)}, {community.City}, LA {community.PostalCode}",
            City = community.City,
            StateOrProvince = "LA",
            PostalCode = community.PostalCode,
            CountyOrParish = community.Parish,
            SubdivisionName = subdivision,
            Latitude = lat,
            Longitude = lng,
            BedroomsTotal = beds,
            BathroomsFull = full,
            BathroomsHalf = half,
            BathroomsTotalDecimal = baths,
            LivingArea = area,
            LotSizeAcres = lot,
            YearBuilt = year,
            StoriesTotal = stories,
            GarageSpaces = garage,
            WaterfrontYN = waterfront,
            PoolPrivateYN = pool,
            NewConstructionYN = newConstruction,
            PublicRemarks = $"Sample listing {listingNumber}. This is generated placeholder text for a fictional {(isLand ? "lot" : "home")} in {community.City}. Not a real property.",
            Directions = "Sample directions. Not a real address.",
            ListOfficeName = office.Name,
            ListOfficeMlsId = office.Id,
            ListOfficePhone = office.Phone,
            ListAgentFullName = agent,
            ListAgentMlsId = "SAMPLE-AGENT-" + (Hash(index, 0, 5) % 90 + 10),
            TaxAnnualAmount = isLand ? null : Math.Round(price * 0.006m),
            AssociationFee = kind is "condo" or "townhouse" ? rng.Next(80, 320) : null,
            AssociationFeeFrequency = kind is "condo" or "townhouse" ? "Monthly" : null,
            Details = details,
            Media = Media(index, kind, listingNumber)
        };
    }

    private static List<MediaRecord> Media(int index, string kind, string listingNumber)
    {
        // Land shows only the empty-lot scene; everything else shows the house and camp scenes.
        var pool = kind == "land" ? PhotoNames.Where(n => n.StartsWith("lot-")).ToArray() : PhotoNames.Where(n => !n.StartsWith("lot-")).ToArray();
        var count = kind == "land" ? 3 + (int)(Hash(index, 0, 6) % 2) : 3 + (int)(Hash(index, 0, 6) % 6);   // land 3 to 4, others 3 to 8
        var start = (int)(Hash(index, 0, 7) % (ulong)pool.Length);
        var step = kind == "land" ? 1 : new[] { 1, 3, 7, 9 }[Hash(index, 0, 8) % 4];   // coprime with 20, so the picks are distinct
        var media = new List<MediaRecord>();
        for (var n = 0; n < count; n++)
        {
            var name = pool[(start + n * step) % pool.Length];
            media.Add(new MediaRecord(n, PhotoUrl(name), $"Sample photo {n + 1} for {listingNumber}", 800, 600));
        }
        return media;
    }
    private static SampleCommunity PickWeighted(Rng rng)
    {
        var total = Communities.Sum(c => c.Weight);
        var roll = rng.Next(0, total);
        foreach (var c in Communities)
        {
            if (roll < c.Weight) return c;
            roll -= c.Weight;
        }
        return Communities[0];
    }
}
