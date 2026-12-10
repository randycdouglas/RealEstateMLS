using ListingSearch.Web.Listings;

namespace ListingSearch.Tests;

public class ListingTextTests
{
    [Theory]
    [InlineData(250000, false, "Residential", null, "$250,000")]
    [InlineData(250000, false, "Residential", "Annually", "$250,000")]
    [InlineData(1200, true, "Residential Lease", null, "$1,200/mo")]
    [InlineData(1200, true, "Residential Lease", "Monthly", "$1,200/mo")]
    [InlineData(85, true, "Residential Lease", null, "$85/mo")]
    [InlineData(85, true, "Residential Lease", "", "$85/mo")]
    [InlineData(27600, true, "Commercial Lease", "Annually", "$27,600/yr")]
    [InlineData(27600, true, "Commercial Lease", "Yearly", "$27,600/yr")]
    [InlineData(23, true, "Commercial Lease", "Annually", "$23/sq ft/yr")]    // guessed per sq ft; "/yr" only because the field says yearly
    [InlineData(23, true, "Commercial Lease", null, "$23/sq ft")]
    [InlineData(23, true, "Commercial Lease", "Monthly", "$23/sq ft")]
    [InlineData(23.5, true, "Commercial Lease", null, "$23.50/sq ft")]
    [InlineData(23, true, "Commercial Lease", "Per Sq Ft/Yr", "$23/sq ft/yr")]
    [InlineData(23, true, "Residential Lease", "Per Sq Ft/Yr", "$23/sq ft/yr")]
    [InlineData(23.5, true, "Commercial Lease", "Sq Ft Annually", "$23.50/sq ft/yr")]
    [InlineData(1500, true, "Commercial Lease", "Weekly", "$1,500/wk")]
    [InlineData(100, true, "Residential Lease", "Daily", "$100/day")]
    [InlineData(1500, true, "Residential Lease", "Negotiable", "$1,500")]
    [InlineData(1500, true, "Commercial Lease", null, "$1,500/mo")]
    public void Every_rule_row(double price, bool rental, string type, string? frequency, string expected)
    {
        Assert.Equal(expected, ListingText.DisplayPrice((decimal)price, rental, type, frequency));
    }

    [Fact]
    public void Map_embed_url_has_a_box_and_marker_with_points_for_decimals()
    {
        Assert.Equal("https://www.openstreetmap.org/export/embed.html?bbox=-90.73,29.574,-90.71,29.586&layer=mapnik&marker=29.58,-90.72", ListingText.MapEmbedUrl(29.58, -90.72));
    }

    [Fact]
    public void Map_embed_url_ignores_the_server_culture()
    {
        var old = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("fr-FR");
            Assert.Contains("marker=29.5,-90.5", ListingText.MapEmbedUrl(29.5, -90.5));
            Assert.Contains("bbox=-90.51,29.494,-90.49,29.506&", ListingText.MapEmbedUrl(29.5, -90.5));
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = old; }
    }
}
