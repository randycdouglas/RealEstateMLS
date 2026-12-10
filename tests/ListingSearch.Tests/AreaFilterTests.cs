using ListingSearch.Web.Listings;

namespace ListingSearch.Tests;

public class AreaFilterTests
{
    [Fact]
    public void Canonical_sorts_and_removes_duplicates_ignoring_case_and_blanks()
    {
        Assert.Equal("Assumption,Lafourche,Terrebonne", AreaFilter.Canonical(" Terrebonne, Lafourche ,,Assumption, TERREBONNE"));
        Assert.Null(AreaFilter.Canonical(null));
        Assert.Null(AreaFilter.Canonical(" , ,"));
        Assert.Empty(AreaFilter.Parse(""));
    }

    [Fact]
    public void Names_with_a_period_or_spaces_are_accepted_and_inner_spaces_collapse()
    {
        Assert.True(AreaFilter.TryNormalize(["St.  Mary", "East Baton Rouge", "  ", null, "st. mary", "Pointe-Coupee", "O'Brien"], out var stored, out var error));
        Assert.Equal("East Baton Rouge,O'Brien,Pointe-Coupee,St. Mary", stored);
        Assert.Equal("", error);
    }

    [Theory]
    [InlineData("A,B")]
    [InlineData("A;B")]
    [InlineData("Terrebonne (LA)")]
    [InlineData("Lafourche\"")]
    public void A_name_with_a_character_it_cannot_have_is_refused_by_name(string name)
    {
        Assert.False(AreaFilter.TryNormalize([name], out var stored, out var error));
        Assert.Null(stored);
        Assert.Equal($"'{name}' has a character a parish name cannot have.", error);
    }

    [Fact]
    public void A_name_of_81_characters_is_refused_and_80_is_accepted()
    {
        Assert.False(AreaFilter.TryNormalize([new string('a', 81)], out _, out var error));
        Assert.Contains("a parish name cannot have", error);
        Assert.True(AreaFilter.TryNormalize([new string('a', 80)], out _, out _));
    }

    [Fact]
    public void Twenty_names_are_accepted_and_twenty_one_refused()
    {
        var names = Enumerable.Range(1, 21).Select(n => "Parish " + n).ToList();
        Assert.True(AreaFilter.TryNormalize(names.Take(20), out _, out _));
        Assert.False(AreaFilter.TryNormalize(names, out var stored, out var error));
        Assert.Null(stored);
        Assert.Equal("Enter up to 20 parishes.", error);
    }

    [Fact]
    public void An_empty_list_means_everywhere()
    {
        Assert.True(AreaFilter.TryNormalize([], out var stored, out _));
        Assert.Null(stored);
        Assert.True(AreaFilter.TryNormalize(["", "  "], out stored, out _));
        Assert.Null(stored);
    }

    [Fact]
    public void Same_ignores_order_case_and_blank_versus_null()
    {
        Assert.True(AreaFilter.Same("Lafourche,Terrebonne", "terrebonne, LAFOURCHE"));
        Assert.True(AreaFilter.Same(null, ""));
        Assert.False(AreaFilter.Same("Lafourche", null));
        Assert.False(AreaFilter.Same("Lafourche", "Lafourche,Terrebonne"));
    }
}
