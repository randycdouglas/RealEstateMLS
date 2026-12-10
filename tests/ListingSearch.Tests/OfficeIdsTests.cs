using ListingSearch.Web.Listings;

namespace ListingSearch.Tests;

public class OfficeIdsTests
{
    [Fact]
    public void Order_is_kept_and_duplicates_ignoring_case_and_blanks_are_dropped()
    {
        Assert.True(OfficeIds.TryNormalize([" B44051 ", "l000050", null, "", "b44051", "COMP14"], out var stored, out var error));
        Assert.Equal("B44051,l000050,COMP14", stored);
        Assert.Equal("", error);
        Assert.Equal(["B44051", "l000050", "COMP14"], OfficeIds.Parse(stored));
    }

    [Fact]
    public void Five_ids_are_accepted_and_six_refused()
    {
        var ids = Enumerable.Range(1, 6).Select(n => "OFF" + n).ToList();
        Assert.True(OfficeIds.TryNormalize(ids.Take(5), out _, out _));
        Assert.False(OfficeIds.TryNormalize(ids, out var stored, out var error));
        Assert.Null(stored);
        Assert.Equal("Enter up to 5 office IDs.", error);
    }

    [Theory]
    [InlineData("A,B")]
    [InlineData("A B")]
    [InlineData("B\"1")]
    [InlineData("B'1")]
    [InlineData("B(1)")]
    public void A_comma_space_quote_or_other_character_is_refused_by_name(string id)
    {
        Assert.False(OfficeIds.TryNormalize([id], out var stored, out var error));
        Assert.Null(stored);
        Assert.Equal($"'{id}' has a character an office ID cannot have.", error);
    }

    [Fact]
    public void Dash_underscore_and_period_are_allowed_and_61_characters_are_not()
    {
        Assert.True(OfficeIds.TryNormalize(["A-1_b.2"], out _, out _));
        Assert.True(OfficeIds.TryNormalize([new string('a', 60)], out _, out _));
        Assert.False(OfficeIds.TryNormalize([new string('a', 61)], out _, out _));
    }

    [Fact]
    public void An_empty_list_is_null_and_parse_handles_blanks()
    {
        Assert.True(OfficeIds.TryNormalize([], out var stored, out _));
        Assert.Null(stored);
        Assert.True(OfficeIds.TryNormalize(["", "  ", null], out stored, out _));
        Assert.Null(stored);
        Assert.Empty(OfficeIds.Parse(null));
        Assert.Empty(OfficeIds.Parse(" , "));
    }
}
