using System.Net;
using System.Text.Json.Nodes;
using AngleSharp.Html.Parser;
using ListingSearch.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace ListingSearch.Tests;

public class InquiryTests : IClassFixture<LeadSiteFactory>
{
    private readonly LeadSiteFactory _f;

    public InquiryTests(LeadSiteFactory factory) => _f = factory;

    private static Dictionary<string, string> Fields(string name, string? message = null) =>
        new(LeadSiteFactory.ValidFields) { ["Name"] = name, ["Message"] = message ?? "Is the roof new?" };

    private async Task<Lead> SingleLeadAsync(string name) => Assert.Single(await _f.LeadsAsync(), l => l.Name == name);

    [Fact]
    public async Task A_valid_post_redirects_to_the_thank_you_page_and_stores_one_lead_with_a_server_side_snapshot()
    {
        var response = await _f.PostInquiryAsync(_f.Client(), "FX-007", Fields("Valid Visitor"));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/inquiry/sent?listing=FX-007", response.Headers.Location!.PathAndQuery);

        var lead = await SingleLeadAsync("Valid Visitor");
        Assert.Equal(("New", "", "Question"), (lead.Status, lead.SpamReason, lead.Request));
        Assert.Equal(("jane@example.com", "985 555 0100", "Is the roof new?"), (lead.Email, lead.Phone, lead.Message));
        Assert.Equal(("FX-007", "106 Oak St, Houma, LA 70360", "$106,000", "Active", false), (lead.ListingId, lead.ListingAddress, lead.ListingPrice, lead.ListingStatus, lead.IsRental));
        Assert.Equal("https://search.test/listing/FX-007", lead.ListingUrl);
        Assert.Equal("fixture", lead.SourceCode);
        Assert.Equal("Searcher Realty uses the information you send to respond to your request. See the Privacy Policy.", lead.ConsentText);
        Assert.Equal(0, lead.Attempts);
        Assert.Null(lead.DeliveredUtc);
    }

    [Fact]
    public async Task The_thank_you_page_names_the_brokerage_links_back_and_carries_no_visitor_value()
    {
        var client = _f.Client();
        var response = await client.GetAsync("/inquiry/sent?listing=FX-007");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var doc = new HtmlParser().ParseDocument(await response.Content.ReadAsStringAsync());
        Assert.Equal("Thank you", doc.QuerySelector("h1")!.TextContent);
        Assert.Contains("Searcher Realty has your request and will be in touch.", doc.Body!.TextContent);
        Assert.Contains(doc.QuerySelectorAll("a"), a => a.GetAttribute("href") == "/listing/FX-007/106-oak-st-houma-la-70360");
        Assert.Contains(doc.QuerySelectorAll("a"), a => a.TextContent == "Search homes");

        var gone = new HtmlParser().ParseDocument(await client.GetStringAsync("/inquiry/sent?listing=NOPE"));
        Assert.DoesNotContain("NOPE", gone.Body!.InnerHtml);
        Assert.DoesNotContain(gone.QuerySelectorAll("a"), a => (a.GetAttribute("href") ?? "").StartsWith("/listing/"));
    }

    [Fact]
    public async Task Draining_posts_the_contract_body_with_the_token_header_and_marks_the_lead_delivered()
    {
        _f.Intake.Clear();
        await _f.PostInquiryAsync(_f.Client(), "FX-007", Fields("Delivered Visitor"));
        var result = await _f.DrainAsync();
        Assert.True(result.Sent >= 1);

        var call = Assert.Single(_f.Intake.Calls, c => c.Body.Contains("Delivered Visitor"));
        Assert.Equal(LeadSiteFactory.IntakeUrl, call.Url);
        Assert.Equal(LeadSiteFactory.FakeIntakeToken, call.Token);
        var body = JsonNode.Parse(call.Body)!;
        Assert.Equal(1, body["version"]!.GetValue<int>());
        Assert.Equal("searcher", body["tenant"]!.GetValue<string>());
        Assert.Equal("question", body["request"]!.GetValue<string>());
        Assert.Equal("", body["spamReason"]!.GetValue<string>());
        Assert.Equal("FX-007", body["listing"]!["mlsNumber"]!.GetValue<string>());
        Assert.Equal("https://search.test/listing/FX-007", body["listing"]!["url"]!.GetValue<string>());
        Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ$", body["createdUtc"]!.GetValue<string>());

        var lead = await SingleLeadAsync("Delivered Visitor");
        Assert.NotNull(lead.DeliveredUtc);
        Assert.Equal(1, lead.Attempts);
        Assert.Matches(@"^\d+$", lead.RemoteId);
    }

    [Theory]
    [InlineData("honeypot")]
    [InlineData("fast")]
    [InlineData("token")]
    public async Task Spam_looks_like_success_is_stored_as_spam_and_delivered_flagged(string reason)
    {
        _f.Intake.Clear();
        var name = "Spam " + reason;
        var hidden = new Dictionary<string, string>();
        TimeSpan? wait = null;
        if (reason == "honeypot") hidden["reference_code"] = "bot@example.com";
        if (reason == "fast") wait = TimeSpan.FromSeconds(1);
        if (reason == "token") hidden["t"] = "not-a-token";
        var response = await _f.PostInquiryAsync(_f.Client(), "FX-007", Fields(name), wait, hidden);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/inquiry/sent?listing=FX-007", response.Headers.Location!.PathAndQuery);

        var lead = await SingleLeadAsync(name);
        Assert.Equal(("Spam", reason), (lead.Status, lead.SpamReason));
        await _f.DrainAsync();
        var call = Assert.Single(_f.Intake.Calls, c => c.Body.Contains(name));
        Assert.Equal(reason, JsonNode.Parse(call.Body)!["spamReason"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_form_open_for_more_than_two_hours_asks_again_and_stores_nothing()
    {
        var response = await _f.PostInquiryAsync(_f.Client(), "FX-007", Fields("Slow Visitor"), TimeSpan.FromHours(2) + TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var doc = new HtmlParser().ParseDocument(await response.Content.ReadAsStringAsync());
        Assert.Contains("This form was open for a long time. Please send it again.", doc.QuerySelector(".error-summary")!.TextContent);
        Assert.DoesNotContain(await _f.LeadsAsync(), l => l.Name == "Slow Visitor");
        Assert.Equal("Slow Visitor", doc.QuerySelector("#inquiry-Name")!.GetAttribute("value"));
    }

    [Fact]
    public async Task An_invalid_post_shows_a_summary_with_links_inline_messages_kept_values_and_an_error_title()
    {
        var fields = Fields("", "Kept message");
        fields["Email"] = "not-an-email";
        var response = await _f.PostInquiryAsync(_f.Client(), "FX-007", fields);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var doc = new HtmlParser().ParseDocument(await response.Content.ReadAsStringAsync());
        Assert.StartsWith("Error: ", doc.QuerySelector("title")!.TextContent);
        var links = doc.QuerySelectorAll(".error-summary li a").ToList();
        Assert.Equal(["#inquiry-Name", "#inquiry-Email"], links.Select(a => a.GetAttribute("href")).ToList());
        foreach (var link in links) Assert.NotNull(doc.QuerySelector(link.GetAttribute("href")!));
        Assert.Equal("Enter your name.", doc.QuerySelector("#inquiry-Name-error")!.TextContent.Replace("Error: ", ""));
        Assert.Equal("true", doc.QuerySelector("#inquiry-Name")!.GetAttribute("aria-invalid"));
        Assert.Equal("Kept message", doc.QuerySelector("#inquiry-Message")!.TextContent);
        Assert.Equal("not-an-email", doc.QuerySelector("#inquiry-Email")!.GetAttribute("value"));
        Assert.DoesNotContain(await _f.LeadsAsync(), l => l.Message == "Kept message");
    }

    [Fact]
    public async Task A_withheld_address_never_reaches_the_lead()
    {
        await _f.PostInquiryAsync(_f.Client(), "FX-WITHHELD", Fields("Withheld Visitor"));
        var lead = await SingleLeadAsync("Withheld Visitor");
        Assert.Equal("", lead.ListingAddress);
        Assert.Equal("FX-WITHHELD", lead.ListingId);
        Assert.DoesNotContain("Secret", lead.Message + lead.ListingAddress + lead.ListingUrl);
    }

    [Fact]
    public async Task A_post_without_the_antiforgery_token_is_a_friendly_400_and_stores_nothing()
    {
        var response = await _f.PostInquiryAsync(_f.Client(), "FX-007", Fields("No Token Visitor"), withAntiforgery: false);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.Contains("That form could not be sent. Go back, reload the page and try again.", text);
        Assert.DoesNotContain(await _f.LeadsAsync(), l => l.Name == "No Token Visitor");
    }

    [Fact]
    public async Task The_form_markup_has_labels_autocomplete_a_hidden_honeypot_and_no_placeholders_or_required_attributes()
    {
        var doc = await LeadSiteFactory.PageAsync(_f.Client(), "/listing/FX-007");
        Assert.Equal("Ask Searcher Realty about this property", doc.QuerySelector("#inquiry h2")!.TextContent);
        Assert.Equal("Your request goes to Searcher Realty. It does not go to the listing brokerage.", doc.QuerySelector(".inquiry__to")!.TextContent);
        var form = doc.QuerySelector("#inquiry form")!;
        Assert.Equal("post", form.GetAttribute("method"));
        Assert.NotNull(form.GetAttribute("novalidate"));
        Assert.Equal("/listing/FX-007/106-oak-st-houma-la-70360#inquiry", form.GetAttribute("action"));
        Assert.NotNull(form.QuerySelector("input[name=__RequestVerificationToken]"));
        Assert.NotNull(form.QuerySelector("input[type=hidden][name=t]"));
        var hp = form.QuerySelector("div.hp[aria-hidden=true] input[name=reference_code]")!;
        Assert.Equal("-1", hp.GetAttribute("tabindex"));
        Assert.Equal("off", hp.GetAttribute("autocomplete"));
        foreach (var control in form.QuerySelectorAll("input:not([type=hidden]):not([type=radio]), textarea"))
        {
            Assert.Null(control.GetAttribute("placeholder"));
            Assert.Null(control.GetAttribute("required"));
            Assert.NotNull(form.QuerySelector($"label[for='{control.Id}']"));
        }
        Assert.Equal("name", form.QuerySelector("#inquiry-Name")!.GetAttribute("autocomplete"));
        Assert.Equal("email", form.QuerySelector("#inquiry-Email")!.GetAttribute("autocomplete"));
        Assert.Equal("tel", form.QuerySelector("#inquiry-Phone")!.GetAttribute("autocomplete"));
        var radios = form.QuerySelectorAll("input[type=radio][name=Request]").ToList();
        Assert.Equal(["Question", "Showing"], radios.Select(r => r.GetAttribute("value")).ToList());
        Assert.NotNull(radios[0].GetAttribute("checked"));
        Assert.Null(radios[1].GetAttribute("checked"));
        Assert.Contains("Ask a question", form.TextContent);
        Assert.Contains("Schedule a showing", form.TextContent);
        Assert.Equal(LeadSiteFactory.PrivacyUrl, form.QuerySelector(".form-consent a")!.GetAttribute("href"));
        Assert.Equal("#inquiry", doc.QuerySelector(".listing__ask a")!.GetAttribute("href"));
        // ListingAttribution stays above the gallery and the form comes after "About this home".
        var html = doc.Body!.InnerHtml;
        Assert.True(html.IndexOf("listing-attribution", StringComparison.Ordinal) < html.IndexOf("class=\"gallery", StringComparison.Ordinal) || !html.Contains("listing-attribution"));
    }

    [Fact]
    public async Task The_form_is_not_shown_for_a_listing_the_site_does_not_show()
    {
        var response = await _f.Client().GetAsync("/listing/FX-REMOVED");
        Assert.Equal(HttpStatusCode.Gone, response.StatusCode);
        Assert.DoesNotContain("id=\"inquiry\"", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task An_own_listing_does_not_say_the_request_skips_the_listing_brokerage()
    {
        await _f.WithDbAsync(async db =>
        {
            await db.Tenants.Where(t => t.Key == "searcher").ExecuteUpdateAsync(s => s.SetProperty(t => t.OfficeMlsIds, "OWN1"));
            await db.Listings.Where(l => l.ListingId == "FX-008").ExecuteUpdateAsync(s => s.SetProperty(l => l.ListOfficeMlsId, "OWN1"));
            return 0;
        });
        try
        {
            var doc = await LeadSiteFactory.PageAsync(_f.Client(), "/listing/FX-008");
            Assert.Equal("Your request goes to Searcher Realty.", doc.QuerySelector(".inquiry__to")!.TextContent);
        }
        finally
        {
            await _f.WithDbAsync(async db => { await db.Tenants.Where(t => t.Key == "searcher").ExecuteUpdateAsync(s => s.SetProperty(t => t.OfficeMlsIds, (string?)null)); return 0; });
        }
    }

    [Fact]
    public async Task Without_an_intake_url_and_token_there_is_no_form_and_a_post_is_a_404()
    {
        using var plain = new SearchDataFactory();
        var client = plain.ClientFor(SearchFixture.Host);
        // The data factory seeds on initialize; do it by hand here.
        await ((IAsyncLifetime)plain).InitializeAsync();
        var doc = await LeadSiteFactory.PageAsync(client, "/listing/FX-007");
        Assert.Null(doc.QuerySelector("#inquiry"));
        Assert.Null(doc.QuerySelector(".listing__ask"));
        var post = await client.PostAsync("/listing/FX-007", new FormUrlEncodedContent(new Dictionary<string, string> { ["Name"] = "Nobody" }));
        Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);
    }

    [Fact]
    public async Task A_short_token_leaves_the_form_off()
    {
        using var factory = new ShortTokenFactory();
        await ((IAsyncLifetime)factory).InitializeAsync();
        var doc = await LeadSiteFactory.PageAsync(factory.ClientFor(SearchFixture.Host), "/listing/FX-007");
        Assert.Null(doc.QuerySelector("#inquiry"));
    }

    private sealed class ShortTokenFactory : LeadSiteFactory
    {
        protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?> { ["Leads:searcher:Token"] = "too-short" };
    }

    [Fact]
    public async Task The_unavailable_state_has_no_form()
    {
        await _f.WithDbAsync(async db =>
        {
            await db.ListingSources.Where(s => s.Code == "fixture").ExecuteUpdateAsync(s => s.SetProperty(x => x.MaxDataAgeHours, 1));
            return 0;
        });
        try
        {
            _f.Clock.Advance(TimeSpan.FromDays(2));
            var doc = await LeadSiteFactory.PageAsync(_f.Client(), "/listing/FX-007");
            Assert.Null(doc.QuerySelector("#inquiry"));
        }
        finally
        {
            await _f.WithDbAsync(async db => { await db.ListingSources.Where(s => s.Code == "fixture").ExecuteUpdateAsync(s => s.SetProperty(x => x.MaxDataAgeHours, (int?)null)); return 0; });
        }
    }
}
