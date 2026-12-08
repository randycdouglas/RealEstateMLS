using ListingSearch.Web.Data;
using ListingSearch.Web.Listings;

namespace ListingSearch.Tests;

public class ListingMapperTests
{

    [Theory]
    [InlineData("Residential", "Single Family Residence", "house")]
    [InlineData("Residential", "Condominium", "condo")]
    [InlineData("Residential", "Townhouse", "townhouse")]
    [InlineData("Residential", "Townhome", "townhouse")]
    [InlineData("Residential Income", "Duplex", "multi")]
    [InlineData("Residential", "Triplex", "multi")]
    [InlineData("Land", "Residential Lot", "land")]
    [InlineData("Residential", "Manufactured Home", "mobile")]
    [InlineData("Residential", "Mobile Home", "mobile")]
    [InlineData("Commercial Sale", "Retail", "commercial")]
    [InlineData("Residential Lease", "Single Family Residence", "rental")]
    [InlineData(null, null, "house")]
    public void TypeBucket_maps_reso_types_to_the_type_filter_values(string? type, string? subType, string expected) =>
        Assert.Equal(expected, ListingMapper.TypeBucket(type, subType));

    [Theory]
    [InlineData(190000, 200000, true)]
    [InlineData(200000, 200000, false)]
    [InlineData(210000, 200000, false)]
    [InlineData(190000, null, false)]
    [InlineData(190000, 0, false)]
    public void PriceReduced_is_true_only_when_the_price_fell_below_the_original(int price, int? original, bool expected) =>
        Assert.Equal(expected, ListingMapper.PriceReduced(price, original));

    [Fact]
    public void AddressSlug_is_a_decorative_lower_case_hyphenated_address()
    {
        var r = new ListingRecord { ListingKey = "K", ListingId = "1", StandardStatus = "Active", StreetNumber = "123", StreetName = "Tallow Reed Ln", City = "Bayou Cane", StateOrProvince = "LA", PostalCode = "70360" };
        Assert.Equal("123-tallow-reed-ln-bayou-cane-la-70360", ListingMapper.AddressSlug(r));
        Assert.Equal("", ListingMapper.AddressSlug(new ListingRecord { ListingKey = "K", ListingId = "1", StandardStatus = "Active" }));
        Assert.Equal("12-oak-st-unit-4b-houma", ListingMapper.AddressSlug(new ListingRecord { ListingKey = "K", ListingId = "1", StandardStatus = "Active", StreetNumber = "12", StreetName = "Oak St.", UnitNumber = "Unit #4B", City = "Houma" }));
    }

    [Fact]
    public void Apply_copies_the_fields_sets_the_derived_columns_and_clears_removed()
    {
        var now = new DateTime(2026, 6, 1, 8, 0, 0, DateTimeKind.Utc);
        var r = new ListingRecord
        {
            ListingKey = "K9", ListingId = "SAMPLE-9", StandardStatus = "Pending", PropertyType = "Residential", PropertySubType = "Condominium",
            ListPrice = 150000, OriginalListPrice = 160000, ModificationTimestamp = now.AddDays(-1), StreetNumber = "9", StreetName = "Bellrush Dr", City = "Houma", StateOrProvince = "LA", PostalCode = "70360",
            Latitude = 29.6, Longitude = -90.7, Media = [new MediaRecord(1, "/sample/b.svg", null, 800, 600), new MediaRecord(0, "/sample/a.svg", null, 800, 600)]
        };
        var l = new Listing { Removed = true };
        ListingMapper.Apply(l, r, now);
        Assert.Equal(("K9", "SAMPLE-9", "Pending", 150000m), (l.ListingKey, l.ListingId, l.StandardStatus, l.ListPrice));
        Assert.Equal(("condo", true, "9-bellrush-dr-houma-la-70360"), (l.TypeBucket, l.PriceReduced, l.AddressSlug));
        Assert.False(l.Removed);
        Assert.Equal((2, "/sample/a.svg"), (l.PhotoCount, l.PrimaryPhotoUrl));
        Assert.Equal((now, now), (l.FirstSeenUtc, l.LastSeenUtc));
        ListingMapper.Apply(l, r, now.AddHours(1));
        Assert.Equal((now, now.AddHours(1)), (l.FirstSeenUtc, l.LastSeenUtc));
    }

    [Fact]
    public void Coordinates_of_zero_zero_are_treated_as_absent()
    {
        var l = new Listing();
        ListingMapper.Apply(l, new ListingRecord { ListingKey = "K", ListingId = "1", StandardStatus = "Active", Latitude = 0, Longitude = 0 }, DateTime.UtcNow);
        Assert.Null(l.Latitude);
        Assert.Null(l.Longitude);
    }
}
