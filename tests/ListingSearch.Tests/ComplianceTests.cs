using System.Net;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using ListingSearch.Web.Data;
using ListingSearch.Web.Listings;
using Microsoft.EntityFrameworkCore;

namespace ListingSearch.Tests;

/// <summary>Pure rules of slice L5: attribution levels, disclaimer tokens, Central time.</summary>
public class ComplianceUnitTests
{
    [Theory]
    [InlineData(AttributionLevel.None, null, null, null)]
    [InlineData(AttributionLevel.Office, "Bayou Realty", null, null)]
    [InlineData(AttributionLevel.OfficeAndAgent, "Bayou Realty", "Pat Lee", null)]
    [InlineData(AttributionLevel.OfficeAgentAndPhone, "Bayou Realty", "Pat Lee", "985-555-0100")]
    public void Each_level_keeps_exactly_what_it_allows(AttributionLevel level, string? office, string? agent, string? phone)
    {
        var model = AttributionModel.For(level, "Bayou Realty", "Pat Lee", "985-555-0100");
        Assert.Equal((office, agent, phone), (model.Office, model.Agent, model.Contact));
    }

    [Fact]
    public void A_listing_with_no_office_has_no_attribution_at_any_level()
    {
        foreach (var level in Enum.GetValues<AttributionLevel>())
            Assert.True(AttributionModel.For(level, "  ", "Pat Lee", "985-555-0100").IsEmpty);
    }

    [Fact]
    public void Missing_agent_or_phone_are_left_out_not_invented()
    {
        var model = AttributionModel.For(AttributionLevel.OfficeAgentAndPhone, "Bayou Realty", null, " ");
        Assert.Equal(("Bayou Realty", null, null), (model.Office, model.Agent, model.Contact));
    }

    [Fact]
    public void Disclaimer_tokens_are_substituted_and_unknown_ones_are_left_alone()
    {
        var text = ComplianceText.Substitute("{MlsName} data for {BrokerageName}, {Year}. Updated {LastUpdated}. {Other}",
            "Test MLS", "Test Realty", new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc), new DateTime(2026, 12, 9, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal("Test MLS data for Test Realty, 2026. Updated Dec 1, 2026, 6:00 AM CST. {Other}", text);
    }

    [Fact]
    public void The_year_token_is_the_Central_year_and_a_missing_update_time_leaves_the_token_empty()
    {
        // 2027-01-01 03:00 UTC is still 2026 in Central time.
        Assert.Equal("2026", ComplianceText.Substitute("{Year}", "m", "b", null, new DateTime(2027, 1, 1, 3, 0, 0, DateTimeKind.Utc)));
        Assert.Equal("Updated .", ComplianceText.Substitute("Updated {LastUpdated}.", "m", "b", null, DateTime.UtcNow));
    }

    [Fact]
    public void The_last_updated_time_is_in_Central_time_with_daylight_saving()
    {
        Assert.Equal("Dec 1, 2026, 6:00 AM CST", ListingText.Updated(new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc)));
        Assert.Equal("Jul 4, 2026, 7:30 AM CDT", ListingText.Updated(new DateTime(2026, 7, 4, 12, 30, 0, DateTimeKind.Utc)));
    }

    [Fact]
    public void A_disclaimer_is_split_into_one_paragraph_per_line()
    {
        Assert.Equal(["One.", "Two."], ComplianceText.Paragraphs("One.\r\n\r\n  Two.  \n"));
    }
}

/// <summary>Slice L5 acceptance, through the real pages: attribution, footer, staleness, displayable statuses.</summary>
public class ComplianceTests : IClassFixture<SearchDataFactory>
{
    private readonly SearchDataFactory _factory;
    private readonly HttpClient _client;

    public ComplianceTests(SearchDataFactory factory)
    {
        _factory = factory;
        _client = factory.ClientFor(SearchFixture.Host);
    }

    private async Task<(HttpStatusCode Status, IHtmlDocument Doc)> Fetch(string url)
    {
        var response = await _client.GetAsync(url);
        return (response.StatusCode, new HtmlParser().ParseDocument(await response.Content.ReadAsStringAsync()));
    }

    /// <summary>Sets columns on the fixture source (or, with <paramref name="listing"/>, a listing), runs the test and restores the previous values.</summary>
    private async Task WithSource(Action<ListingSource> change, Func<Task> test, Action<Listing>? listing = null, string listingId = "FX-007")
    {
        ListingSource before = null!;
        Listing? beforeListing = null;
        await _factory.WithDbAsync(async db =>
        {
            var source = await db.ListingSources.SingleAsync(s => s.Id == _factory.Data.SourceId);
            before = Clone(source);
            change(source);
            if (listing is not null)
            {
                var l = await db.Listings.SingleAsync(x => x.SourceId == source.Id && x.ListingId == listingId);
                beforeListing = new Listing { ListOfficeName = l.ListOfficeName, ListAgentFullName = l.ListAgentFullName, ListOfficePhone = l.ListOfficePhone, CloseDate = l.CloseDate };
                listing(l);
            }
            await db.SaveChangesAsync();
            return 0;
        });
        try { await test(); }
        finally
        {
            await _factory.WithDbAsync(async db =>
            {
                var source = await db.ListingSources.SingleAsync(s => s.Id == _factory.Data.SourceId);
                Restore(source, before);
                if (beforeListing is not null)
                {
                    var l = await db.Listings.SingleAsync(x => x.SourceId == source.Id && x.ListingId == listingId);
                    l.ListOfficeName = beforeListing.ListOfficeName; l.ListAgentFullName = beforeListing.ListAgentFullName;
                    l.ListOfficePhone = beforeListing.ListOfficePhone; l.CloseDate = beforeListing.CloseDate;
                }
                await db.SaveChangesAsync();
                return 0;
            });
        }
    }

    private static ListingSource Clone(ListingSource s) => (ListingSource)new ListingSource().Also(c => Restore(c, s));

    private static void Restore(ListingSource to, ListingSource from)
    {
        to.DisplayableStatuses = from.DisplayableStatuses; to.SoldDisplayMonths = from.SoldDisplayMonths; to.MaxDataAgeHours = from.MaxDataAgeHours;
        to.LastSuccessfulSyncUtc = from.LastSuccessfulSyncUtc; to.MlsDisplayName = from.MlsDisplayName; to.DisclaimerText = from.DisclaimerText;
        to.CopyrightText = from.CopyrightText; to.ShowLastUpdated = from.ShowLastUpdated; to.AttributionOnResults = from.AttributionOnResults;
        to.AttributionOnDetail = from.AttributionOnDetail; to.ShowListingIdLabel = from.ShowListingIdLabel;
        to.RequireBrokerageNameOnEveryPage = from.RequireBrokerageNameOnEveryPage; to.ShowFairHousingMark = from.ShowFairHousingMark;
    }

    private static void Office(Listing l) { l.ListOfficeName = "Bayou Test Realty"; l.ListAgentFullName = "Pat Lee"; l.ListOfficePhone = "985-555-0100"; }

    // ---- Attribution (component output follows each setting) ----

    [Theory]
    [InlineData(AttributionLevel.None, null)]
    [InlineData(AttributionLevel.Office, "Listed by Bayou Test Realty")]
    [InlineData(AttributionLevel.OfficeAndAgent, "Listed by Bayou Test Realty, Pat Lee")]
    [InlineData(AttributionLevel.OfficeAgentAndPhone, "Listed by Bayou Test Realty, Pat Lee · 985-555-0100")]
    public async Task The_results_card_follows_AttributionOnResults(AttributionLevel level, string? expected)
    {
        await WithSource(s => { s.AttributionOnResults = level; s.AttributionOnDetail = AttributionLevel.None; }, async () =>
        {
            var (_, doc) = await Fetch("/search?minPrice=106000&maxPrice=106000");
            var card = Assert.Single(doc.QuerySelectorAll(".listing-card"));
            var text = card.QuerySelector(".listing-attribution")?.TextContent.Trim();
            Assert.Equal(expected, text);
            // The detail setting is independent.
            var (_, detail) = await Fetch("/listing/FX-007");
            Assert.Null(detail.QuerySelector(".listing-attribution"));
        }, Office);
    }

    [Theory]
    [InlineData(AttributionLevel.None, null)]
    [InlineData(AttributionLevel.Office, "Listed by Bayou Test Realty")]
    [InlineData(AttributionLevel.OfficeAndAgent, "Listed by Bayou Test Realty, Pat Lee")]
    [InlineData(AttributionLevel.OfficeAgentAndPhone, "Listed by Bayou Test Realty, Pat Lee · 985-555-0100")]
    public async Task The_detail_page_follows_AttributionOnDetail_next_to_the_price(AttributionLevel level, string? expected)
    {
        await WithSource(s => { s.AttributionOnDetail = level; s.AttributionOnResults = AttributionLevel.None; }, async () =>
        {
            var (_, doc) = await Fetch("/listing/FX-007");
            Assert.Equal(expected, doc.QuerySelector(".listing-attribution")?.TextContent.Trim());
            if (expected is not null)
            {
                // Adjacent to the price: directly after the header that holds it, before the gallery.
                Assert.True(doc.QuerySelector(".listing__header")!.NextElementSibling!.ClassList.Contains("listing-attribution"));
            }
            var (_, results) = await Fetch("/search?minPrice=106000&maxPrice=106000");
            Assert.Null(results.QuerySelector(".listing-attribution"));
        }, Office);
    }

    // ---- Footer: disclaimer, copyright, last updated, tokens ----

    [Fact]
    public async Task The_footer_substitutes_tokens_and_shows_last_updated_in_Central_time()
    {
        await WithSource(s =>
        {
            s.MlsDisplayName = "Fixture Board MLS";
            s.DisclaimerText = "Data from {MlsName} for {BrokerageName}, {Year}.\nUpdated {LastUpdated}.";
            s.CopyrightText = "(c) {Year} {MlsName}";
            s.ShowLastUpdated = true;
        }, async () =>
        {
            var year = ListingText.CentralYear(DateTime.UtcNow);
            var (_, doc) = await Fetch("/search");
            var footer = doc.QuerySelector(".site-footer .compliance-footer")!;
            Assert.Equal([$"Data from Fixture Board MLS for Searcher Realty, {year}.", "Updated Dec 1, 2026, 6:00 AM CST."],
                footer.QuerySelectorAll(".compliance-footer__disclaimer").Select(p => p.TextContent).ToList());
            Assert.Equal($"(c) {year} Fixture Board MLS", footer.QuerySelector(".compliance-footer__copyright")!.TextContent);
            Assert.Equal("Listing data last updated Dec 1, 2026, 6:00 AM CST", footer.QuerySelector(".compliance-footer__updated")!.TextContent);
            Assert.DoesNotContain("{", footer.TextContent);
        });
    }

    [Fact]
    public async Task Last_updated_is_hidden_unless_switched_on_and_the_footer_is_empty_without_a_profile()
    {
        await WithSource(s => { s.ShowLastUpdated = false; s.DisclaimerText = null; s.CopyrightText = null; }, async () =>
        {
            var (_, doc) = await Fetch("/search");
            Assert.Null(doc.QuerySelector(".compliance-footer"));
        });
        await WithSource(s => { s.ShowLastUpdated = false; s.DisclaimerText = "Plain."; }, async () =>
        {
            var (_, doc) = await Fetch("/search");
            Assert.Null(doc.QuerySelector(".compliance-footer__updated"));
            Assert.Equal("Plain.", doc.QuerySelector(".compliance-footer__disclaimer")!.TextContent);
        });
    }

    [Fact]
    public async Task Fair_housing_mark_and_brokerage_name_follow_their_flags()
    {
        var (_, plain) = await Fetch("/search");
        Assert.Null(plain.QuerySelector(".compliance-footer__fair-housing"));
        Assert.NotNull(plain.QuerySelector(".site-footer__name"));

        await WithSource(s => { s.ShowFairHousingMark = true; s.RequireBrokerageNameOnEveryPage = false; }, async () =>
        {
            var (_, doc) = await Fetch("/search");
            Assert.Equal("Equal Housing Opportunity", doc.QuerySelector(".compliance-footer__fair-housing")!.TextContent.Trim());
            Assert.Null(doc.QuerySelector(".site-footer__name"));
            // The header always carries the brokerage.
            Assert.Contains("Searcher Realty", doc.QuerySelector(".site-header")!.TextContent);
        });
    }

    [Fact]
    public async Task The_listing_number_label_comes_from_the_source()
    {
        await WithSource(s => s.ShowListingIdLabel = "Ref.", async () =>
            Assert.Equal("Ref. FX-007", (await Fetch("/listing/FX-007")).Doc.QuerySelector(".listing__mls")!.TextContent));
        await WithSource(s => s.ShowListingIdLabel = " ", async () =>
            Assert.Equal("Listing # FX-007", (await Fetch("/listing/FX-007")).Doc.QuerySelector(".listing__mls")!.TextContent));
    }

    // ---- Staleness ----

    [Fact]
    public async Task Data_older_than_the_maximum_age_shows_the_notice_and_no_listings()
    {
        // The fixture's last successful sync is 1 December 2026, long before the real clock the app runs on.
        await WithSource(s => s.MaxDataAgeHours = 1, async () =>
        {
            var (searchStatus, search) = await Fetch("/search");
            Assert.Equal(HttpStatusCode.OK, searchStatus);
            Assert.NotNull(search.QuerySelector(".data-unavailable"));
            Assert.Empty(search.QuerySelectorAll(".listing-card"));
            Assert.Null(search.QuerySelector(".setting-up"));

            var (detailStatus, detail) = await Fetch("/listing/FX-007");
            Assert.Equal(HttpStatusCode.OK, detailStatus);
            Assert.NotNull(detail.QuerySelector(".data-unavailable"));
            Assert.Null(detail.QuerySelector(".listing__title"));

            var (_, home) = await Fetch("/");
            Assert.NotNull(home.QuerySelector(".data-unavailable"));
            Assert.Null(home.QuerySelector(".city-links"));

            // The MLS-number shortcut does not leak a listing either.
            var redirect = await _client.GetAsync("/search?q=FX-007");
            Assert.Equal(HttpStatusCode.OK, redirect.StatusCode);
        });
    }

    [Fact]
    public async Task Recent_data_within_the_maximum_age_is_shown()
    {
        await WithSource(s => { s.MaxDataAgeHours = 24; s.LastSuccessfulSyncUtc = DateTime.UtcNow.AddHours(-2); }, async () =>
        {
            var (_, search) = await Fetch("/search");
            Assert.Null(search.QuerySelector(".data-unavailable"));
            Assert.NotEmpty(search.QuerySelectorAll(".listing-card"));
            Assert.Equal(HttpStatusCode.OK, (await Fetch("/listing/FX-007")).Status);
        });
    }

    [Fact]
    public async Task With_no_maximum_age_old_data_is_never_blocked()
    {
        await WithSource(s => { s.MaxDataAgeHours = null; s.LastSuccessfulSyncUtc = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc); }, async () =>
        {
            var (_, search) = await Fetch("/search");
            Assert.Null(search.QuerySelector(".data-unavailable"));
            Assert.NotEmpty(search.QuerySelectorAll(".listing-card"));
            Assert.Equal(HttpStatusCode.OK, (await Fetch("/listing/FX-007")).Status);
        });
    }

    // ---- Displayable statuses and the sold window ----

    [Fact]
    public async Task A_status_the_source_may_not_display_cannot_be_reached_by_query_or_by_detail_url()
    {
        // The fixture source displays Active and Pending only.
        var (_, sold) = await Fetch("/search?status=sold");
        Assert.Empty(sold.QuerySelectorAll(".listing-card"));
        var (_, both) = await Fetch("/search?status=active,pending,sold&maxPrice=191000&minPrice=189000");
        Assert.Empty(both.QuerySelectorAll(".listing-card"));
        Assert.Equal(HttpStatusCode.Gone, (await Fetch("/listing/FX-SOLD")).Status);   // known to the tenant, no longer shown (L16 4.6)
        Assert.Equal(HttpStatusCode.OK, (await Fetch("/listing/FX-PENDING")).Status);

        await WithSource(s => s.DisplayableStatuses = "Active", async () =>
        {
            Assert.Equal(HttpStatusCode.Gone, (await Fetch("/listing/FX-PENDING")).Status);
            var (_, pending) = await Fetch("/search?status=pending");
            Assert.Empty(pending.QuerySelectorAll(".listing-card"));
        });
    }

    [Fact]
    public async Task Sold_listings_show_only_within_the_sold_window_when_sold_display_is_allowed()
    {
        var closedRecently = DateTime.UtcNow.AddMonths(-2);
        await WithSource(s => { s.DisplayableStatuses = "Active,Pending,Closed"; s.SoldDisplayMonths = 6; }, async () =>
        {
            Assert.Equal(HttpStatusCode.OK, (await Fetch("/listing/FX-SOLD")).Status);
            var (_, results) = await Fetch("/search?status=sold");
            Assert.Single(results.QuerySelectorAll(".listing-card"));
        }, l => l.CloseDate = closedRecently, "FX-SOLD");

        await WithSource(s => { s.DisplayableStatuses = "Active,Pending,Closed"; s.SoldDisplayMonths = 6; }, async () =>
        {
            Assert.Equal(HttpStatusCode.Gone, (await Fetch("/listing/FX-SOLD")).Status);   // known to the tenant, no longer shown (L16 4.6)
            var (_, results) = await Fetch("/search?status=sold");
            Assert.Empty(results.QuerySelectorAll(".listing-card"));
        }, l => l.CloseDate = DateTime.UtcNow.AddMonths(-12), "FX-SOLD");

        // No window: any close date is shown once Closed is displayable.
        await WithSource(s => { s.DisplayableStatuses = "Active,Pending,Closed"; s.SoldDisplayMonths = null; }, async () =>
            Assert.Equal(HttpStatusCode.OK, (await Fetch("/listing/FX-SOLD")).Status),
            l => l.CloseDate = DateTime.UtcNow.AddYears(-5), "FX-SOLD");
    }

    // ---- Every listing-rendering page carries the compliance components ----

    [Fact]
    public async Task Every_listing_rendering_page_carries_the_compliance_components()
    {
        await WithSource(s =>
        {
            s.DisclaimerText = "Disclaimer for {MlsName}.";
            s.ShowLastUpdated = true;
            s.AttributionOnResults = AttributionLevel.Office;
            s.AttributionOnDetail = AttributionLevel.Office;
        }, async () =>
        {
            foreach (var url in new[] { "/", "/search", "/search?view=grid", "/search?page=2", "/listing/FX-007" })
            {
                var (status, doc) = await Fetch(url);
                Assert.Equal(HttpStatusCode.OK, status);
                Assert.True(doc.QuerySelector(".site-footer .compliance-footer .compliance-footer__disclaimer") is not null, $"{url} has no compliance footer");
                Assert.True(doc.QuerySelector(".compliance-footer__updated") is not null, $"{url} has no last-updated line");
            }
            var (_, results) = await Fetch("/search?minPrice=106000&maxPrice=106000");
            Assert.NotNull(results.QuerySelector(".listing-card .listing-attribution"));
            var (_, detail) = await Fetch("/listing/FX-007");
            Assert.NotNull(detail.QuerySelector(".listing-attribution"));
        }, Office);
    }

    [Fact]
    public async Task The_page_list_covers_every_routable_listing_page()
    {
        // A new page that renders listings must be added to the test above; this fails when a routable page other than the known ones appears.
        var pages = typeof(ListingSearch.Web.Components.App).Assembly.GetTypes()
            .Where(t => t.GetCustomAttributes(typeof(Microsoft.AspNetCore.Components.RouteAttribute), false).Length > 0)
            .Select(t => t.Name).Order().ToList();
        Assert.Equal(["Home", "InquirySent", "Listing", "NotFound", "Search"], pages);   // InquirySent shows no listing data
        await Task.CompletedTask;
    }

    [Fact]
    public async Task The_extra_disclaimer_follows_the_source_disclaimer()
    {
        await _factory.WithDbAsync(async db =>
        {
            (await db.Tenants.SingleAsync(t => t.Key == "searcher")).ExtraDisclaimer = "Extra words from the brokerage.";
            await db.SaveChangesAsync();
            return 0;
        });
        try
        {
            await WithSource(s => s.DisclaimerText = "Source words.", async () =>
            {
                var (_, doc) = await Fetch("/search");
                var order = doc.QuerySelector(".compliance-footer")!.Children.Select(c => c.TextContent.Trim()).ToList();
                Assert.Equal(["Source words.", "Extra words from the brokerage."], order);
            });
        }
        finally
        {
            await _factory.WithDbAsync(async db =>
            {
                (await db.Tenants.SingleAsync(t => t.Key == "searcher")).ExtraDisclaimer = null;
                await db.SaveChangesAsync();
                return 0;
            });
        }
    }
}

internal static class ObjectExtensions
{
    public static T Also<T>(this T value, Action<T> action) { action(value); return value; }
}
