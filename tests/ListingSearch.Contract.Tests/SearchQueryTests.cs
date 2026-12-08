using ListingSearch.Contract;

namespace ListingSearch.Contract.Tests;

public class SearchQueryTests
{
    private const string Home = "https://www.example-realty.com/";

    // Section 7 of the contract. The relative form (path and query) is what SearchQuery produces; composing the base URL (vectors 11, 15 and the base of
    // every other row) is the link builder's job, which arrives with the links slices.
    public static TheoryData<int, SearchQuery, string, string> Vectors => new()
    {
        { 1, new SearchQuery(), "/", "/" },
        { 2, new SearchQuery(), "/search", "/search" },
        { 3, new SearchQuery { City = ["Houma"] }, "/search", "/search?city=Houma" },
        { 4, new SearchQuery { City = ["Bayou Cane"], MaxPrice = 200000 }, "/search", "/search?city=Bayou%20Cane&maxPrice=200000" },
        { 5, new SearchQuery { MaxPrice = 200000, City = ["Houma", "Thibodaux"] }, "/search", "/search?city=Houma,Thibodaux&maxPrice=200000" },
        { 7, new SearchQuery { Beds = 3, Sort = "newest", View = "list", Page = 1 }, "/search", "/search?beds=3" },
        { 9, new SearchQuery { Ours = true }, "/search", "/search?ours=1" },
        { 11, new SearchQuery { City = ["Houma"], Account = "beautifulday" }, "/search", "/search?city=Houma&account=beautifulday" },
        { 12, new SearchQuery { City = ["Houma"], ReturnUrl = "https://www.example-realty.com/areas/houma?x=1" }, "/search", "/search?city=Houma&returnUrl=https%3A%2F%2Fwww.example-realty.com%2Fareas%2Fhouma%3Fx%3D1" },
        { 13, new SearchQuery { ReturnUrl = Home }, "/", "/?returnUrl=https%3A%2F%2Fwww.example-realty.com%2F" },
        { 14, new SearchQuery { MaxPrice = 250000 }, "/homes/bayou-cane", "/homes/bayou-cane?maxPrice=250000" },
        { 16, new SearchQuery { City = ["Houma"], Account = "beautifulday", ReturnUrl = Home }, "/search", "/search?city=Houma&account=beautifulday&returnUrl=https%3A%2F%2Fwww.example-realty.com%2F" },
    };

    [Theory]
    [MemberData(nameof(Vectors))]
    public void Vectors_built_from_values_serialize_canonically(int vector, SearchQuery query, string path, string expected)
    {
        Assert.True(vector > 0);
        Assert.Equal(expected, query.ToRelativeUrl(path));
    }

    [Theory]
    [InlineData("", "/search")]                                                                                         // 2
    [InlineData("?city=Houma", "/search?city=Houma")]                                                                    // 3
    [InlineData("city=Bayou%20Cane&maxPrice=200000", "/search?city=Bayou%20Cane&maxPrice=200000")]                       // 4, as a client wrote it
    [InlineData("maxPrice=200000&city=Houma,Thibodaux", "/search?city=Houma,Thibodaux&maxPrice=200000")]                 // 5: any order in, canonical order out
    [InlineData("minPrice=350000&maxPrice=200000", "/search?minPrice=200000&maxPrice=350000")]                           // 6: inverted range swapped
    [InlineData("beds=3&sort=newest&view=list&page=1", "/search?beds=3")]                                                // 7: defaults dropped
    [InlineData("features=waterfront&type=land,house", "/search?type=house,land&features=waterfront")]                   // 8: enum lists in contract order
    [InlineData("ours=1", "/search?ours=1")]                                                                             // 9
    [InlineData("q=70360&foo=1", "/search?q=70360")]                                                                     // 10: unknown parameter ignored
    [InlineData("city=Houma&account=beautifulday", "/search?city=Houma&account=beautifulday")]                           // 11
    [InlineData("returnUrl=https%3A%2F%2Fwww.example-realty.com%2Fareas%2Fhouma%3Fx%3D1&city=Houma", "/search?city=Houma&returnUrl=https%3A%2F%2Fwww.example-realty.com%2Fareas%2Fhouma%3Fx%3D1")] // 12
    [InlineData("returnUrl=http%3A%2F%2Fwww.example-realty.com%2F&city=Houma", "/search?city=Houma")]                    // 17: not https, ignored
    public void Vectors_parsed_from_a_query_map_to_the_canonical_link(string raw, string expected) =>
        Assert.Equal(expected, SearchQuery.Parse(raw).ToRelativeUrl("/search"));

    [Fact]
    public void The_home_page_with_no_parameters_has_no_question_mark()
    {
        Assert.Equal("", SearchQuery.Parse(null).ToQueryString());
        Assert.Equal("/", SearchQuery.Parse("?").ToRelativeUrl("/"));
    }

    [Theory]
    [InlineData("city=Bayou%20Cane,Houma&zip=70360&minPrice=100000&maxPrice=300000&beds=3&baths=2.5&type=house,condo&status=active,pending&features=waterfront,pool&sort=price-asc&view=grid&page=3")]
    [InlineData("q=Tallow%20Reed%20Ln&minSqft=1000&maxSqft=2500&minLot=0.25&maxLot=2&minYear=1990&maxYear=2020&stories=2&garage=2&open=1&days=14&reduced=1&ours=1&bbox=-91.1,29.3,-90.4,29.9")]
    [InlineData("subdivision=Oak%20Park&parish=Terrebonne&account=beautifulday")]
    public void A_canonical_query_survives_a_round_trip_unchanged(string canonical)
    {
        var query = SearchQuery.Parse(canonical);
        var again = query.ToQueryString();
        Assert.Equal(SearchQuery.Parse(again).ToQueryString(), again);
        // Same set of parameters, re-ordered canonically.
        Assert.Equal(canonical.Split('&').OrderBy(x => x, StringComparer.Ordinal), again.Split('&').OrderBy(x => x, StringComparer.Ordinal));
    }

    [Fact]
    public void Serialization_is_idempotent_and_always_canonical()
    {
        var messy = SearchQuery.Parse("page=2&view=grid&status=pending,active&type=land,house,house&features=pool&sort=updated&city=Houma&q=a%20b");
        Assert.Equal("q=a%20b&city=Houma&type=house,land&status=active,pending&features=pool&sort=updated&view=grid&page=2", messy.ToQueryString());
    }

    [Fact]
    public void A_form_post_style_plus_is_a_space_but_the_canonical_form_never_emits_one()
    {
        var q = SearchQuery.Parse("city=Bayou+Cane&q=oak+st");
        Assert.Equal(["Bayou Cane"], q.City);
        Assert.Equal("oak st", q.Q);
        Assert.Equal("q=oak%20st&city=Bayou%20Cane", q.ToQueryString());
        Assert.DoesNotContain("+", SearchQuery.Parse("q=a%2Bb").ToQueryString());
        Assert.Equal("a+b", SearchQuery.Parse("q=a%2Bb").Q);
    }

    [Fact]
    public void A_comma_inside_a_value_is_encoded_and_a_list_comma_is_literal()
    {
        var q = SearchQuery.Parse("city=Houma%2C%20LA,Thibodaux");
        Assert.Equal(["Houma, LA", "Thibodaux"], q.City);
        Assert.Equal("city=Houma%2C%20LA,Thibodaux", q.ToQueryString());
        Assert.Equal("q=a%2Cb", SearchQuery.Parse("q=a%2Cb").ToQueryString());
    }

    [Fact]
    public void Text_lists_keep_the_clients_order_and_drop_blank_items()
    {
        Assert.Equal(["Thibodaux", "Houma"], SearchQuery.Parse("city=Thibodaux,,%20,Houma").City);
    }

    [Fact]
    public void Empty_and_repeated_parameters_are_treated_as_absent_or_first_wins()
    {
        Assert.Equal("", SearchQuery.Parse("q=&city=&minPrice=&beds=&type=&sort=&page=").ToQueryString());
        Assert.Equal("city=Houma", SearchQuery.Parse("city=&city=Houma&city=Thibodaux").ToQueryString());
    }

    [Theory]
    [InlineData("minPrice=-5", "minPrice=0")]
    [InlineData("maxPrice=99999999999999", "maxPrice=1000000000")]
    [InlineData("beds=500", "beds=20")]
    [InlineData("baths=-1", "baths=0")]
    [InlineData("baths=2.26", "baths=2.3")]
    [InlineData("minYear=5", "minYear=1700")]
    [InlineData("maxYear=9999", "maxYear=2100")]
    [InlineData("days=0", "days=1")]
    [InlineData("days=99999", "days=3650")]
    [InlineData("page=0", "")]
    [InlineData("page=-3", "")]
    [InlineData("page=99999999", "page=10000")]
    [InlineData("garage=99", "garage=10")]
    [InlineData("minSqft=250000", "minSqft=100000")]
    public void Out_of_range_values_are_clamped(string raw, string expected) => Assert.Equal(expected, SearchQuery.Parse(raw).ToQueryString());

    [Theory]
    [InlineData("minPrice=abc")]
    [InlineData("beds=three")]
    [InlineData("page=x")]
    [InlineData("sort=bogus")]
    [InlineData("view=bogus")]
    [InlineData("type=castle")]
    [InlineData("status=nonsense")]
    [InlineData("features=hot-tub")]
    [InlineData("open=yes")]
    [InlineData("reduced=0")]
    [InlineData("bbox=1,2,3")]
    [InlineData("bbox=a,b,c,d")]
    [InlineData("account=Not%20A%20Key!")]
    [InlineData("returnUrl=javascript%3Aalert(1)")]
    [InlineData("returnUrl=ftp%3A%2F%2Fexample.com%2F")]
    public void Values_that_make_no_sense_are_dropped_and_never_throw(string raw) => Assert.Equal("", SearchQuery.Parse(raw).ToQueryString());

    [Theory]
    [InlineData("minSqft=3000&maxSqft=1000", "minSqft=1000&maxSqft=3000")]
    [InlineData("minLot=5&maxLot=0.5", "minLot=0.5&maxLot=5")]
    [InlineData("minYear=2010&maxYear=1990", "minYear=1990&maxYear=2010")]
    [InlineData("bbox=-90.4,29.9,-91.1,29.3", "bbox=-90.4,29.3,-91.1,29.9")]   // only south and north are ordered; a box may span the antimeridian
    public void Inverted_ranges_are_swapped(string raw, string expected) => Assert.Equal(expected, SearchQuery.Parse(raw).ToQueryString());

    [Fact]
    public void One_sided_ranges_are_kept()
    {
        Assert.Equal("minPrice=100000", SearchQuery.Parse("minPrice=100000").ToQueryString());
        Assert.Equal("maxPrice=100000", SearchQuery.Parse("maxPrice=100000").ToQueryString());
    }

    [Fact]
    public void Enum_values_are_case_insensitive_and_status_defaults_to_active()
    {
        var q = SearchQuery.Parse("type=HOUSE,Land&sort=PRICE-ASC&view=GRID&status=ACTIVE");
        Assert.Equal(["house", "land"], q.Type);
        Assert.Equal("price-asc", q.Sort);
        Assert.Equal("grid", q.View);
        Assert.Equal(["active"], q.Status);
        Assert.Equal(["active"], SearchQuery.Parse("").Status);
        Assert.Equal("status=active,sold", SearchQuery.Parse("status=sold,active").ToQueryString());
        Assert.Equal("status=pending", SearchQuery.Parse("status=pending").ToQueryString());
    }

    [Fact]
    public void Overlong_text_and_control_characters_are_trimmed()
    {
        Assert.Equal(200, SearchQuery.Parse("q=" + new string('a', 500)).Q!.Length);
        Assert.Equal("ab", SearchQuery.Parse("q=a%00b").Q);
        Assert.Equal(20, SearchQuery.Parse("city=" + string.Join(",", Enumerable.Range(0, 50).Select(i => "c" + i))).City.Count);
        Assert.Null(SearchQuery.Parse("returnUrl=https%3A%2F%2Fexample.com%2F" + new string('a', 2100)).ReturnUrl);
    }

    [Fact]
    public void Malformed_percent_escapes_do_not_throw()
    {
        var q = SearchQuery.Parse("q=100%&city=%E0%A4%A&%=1&=2&&&");
        Assert.NotNull(q);
    }

    [Fact]
    public void HasFilters_ignores_sort_view_page_account_and_return_link()
    {
        Assert.False(SearchQuery.Parse("sort=price-asc&view=grid&page=4&account=beautifulday&returnUrl=https%3A%2F%2Fa.example.com%2F").HasFilters);
        Assert.True(SearchQuery.Parse("city=Houma").HasFilters);
        Assert.True(SearchQuery.Parse("status=sold").HasFilters);
        Assert.False(SearchQuery.Parse("status=active").HasFilters);
    }

    [Fact]
    public void Page_size_is_fixed_at_24() => Assert.Equal(24, SearchQuery.PageSize);
}
