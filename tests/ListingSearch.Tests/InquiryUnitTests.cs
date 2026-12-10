using System.Text.Json.Nodes;
using ListingSearch.Web.Common.Leads;
using ListingSearch.Web.Data;
using Microsoft.AspNetCore.DataProtection;

namespace ListingSearch.Tests;

public class InquiryUnitTests
{
    private static readonly DateTime Rendered = new(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);

    private static (GuardVerdict, string) Check(bool valid = true, int tokenTenant = 1, string tokenListing = "L1", string honeypot = "", double seconds = 5) =>
        LeadGuard.Check(valid, tokenTenant, tokenListing, 1, "L1", Rendered, Rendered.AddSeconds(seconds), honeypot);

    [Fact]
    public void The_guard_decides_in_order_and_accepts_a_normal_post()
    {
        Assert.Equal((GuardVerdict.Accept, ""), Check());
        Assert.Equal((GuardVerdict.Spam, "token"), Check(valid: false, honeypot: "x", seconds: 1));
        Assert.Equal((GuardVerdict.Spam, "token"), Check(tokenTenant: 2));
        Assert.Equal((GuardVerdict.Spam, "token"), Check(tokenListing: "L2"));
        Assert.Equal((GuardVerdict.Spam, "honeypot"), Check(honeypot: "x", seconds: 1));
        Assert.Equal((GuardVerdict.Spam, "fast"), Check(seconds: 2.9));
        Assert.Equal((GuardVerdict.Accept, ""), Check(seconds: 3));
        Assert.Equal((GuardVerdict.Accept, ""), Check(seconds: 2 * 3600));
        Assert.Equal((GuardVerdict.Expired, ""), Check(seconds: 2 * 3600 + 1));
    }

    [Fact]
    public void A_token_round_trips_and_a_tampered_or_foreign_token_is_not_read()
    {
        var tokens = new LeadFormToken(new EphemeralDataProtectionProvider());
        var id = Guid.NewGuid();
        var token = tokens.Create(7, "FX-007", Rendered, id);
        Assert.True(tokens.TryRead(token, out var tenant, out var listing, out var at, out var submission));
        Assert.Equal((7, "FX-007", Rendered, id), (tenant, listing, at, submission));

        var middle = token.Length / 2;
        Assert.False(tokens.TryRead(token[..middle] + (token[middle] == 'A' ? 'B' : 'A') + token[(middle + 1)..], out _, out _, out _, out _));
        Assert.False(tokens.TryRead("", out _, out _, out _, out _));
        Assert.False(tokens.TryRead(new string('a', 2000), out _, out _, out _, out _));
        Assert.False(new LeadFormToken(new EphemeralDataProtectionProvider()).TryRead(token, out _, out _, out _, out _));

        // A token made for another listing or tenant reads fine but the guard refuses it.
        Assert.True(tokens.TryRead(tokens.Create(7, "FX-008", Rendered), out var t2, out var l2, out _, out _));
        Assert.Equal((GuardVerdict.Spam, "token"), LeadGuard.Check(true, t2, l2, 7, "FX-007", Rendered, Rendered.AddSeconds(5), ""));
        Assert.Equal((GuardVerdict.Spam, "token"), LeadGuard.Check(true, 8, "FX-007", 7, "FX-007", Rendered, Rendered.AddSeconds(5), ""));
    }

    private static Dictionary<string, string> Validate(string request = "Question", string name = "Jane", string email = "jane@example.com", string phone = "", string time = "", string message = "Hello") =>
        InquiryValidator.Validate(InquiryValidator.Normalize(request, name, email, phone, time, message));

    [Fact]
    public void The_validator_accepts_a_good_inquiry_and_explains_each_problem()
    {
        Assert.Empty(Validate());
        Assert.Empty(Validate(email: "", phone: "(985) 555-0100 x2"));
        Assert.Empty(Validate(request: "Showing", message: ""));
        Assert.Equal("Enter your name.", Validate(name: "  ")["Name"]);
        Assert.Equal("Enter an email address in the format name@example.com.", Validate(email: "nope")["Email"]);
        Assert.Equal("Enter an email address or a phone number so we can reply.", Validate(email: "", phone: "")["Email"]);
        Assert.Equal("Enter a phone number, such as 985 555 0100.", Validate(phone: "12345")["Phone"]);
        Assert.Contains("Phone", Validate(phone: "985-555-0100; drop")!.Keys);
        Assert.Equal("Enter a message.", Validate(message: "")["Message"]);
        Assert.Equal("Choose one of the listed options.", Validate(request: "Buy")["Request"]);
        Assert.Contains("Name", Validate(name: new string('x', 201)).Keys);
        Assert.Contains("Message", Validate(message: new string('x', 4001)).Keys);
        Assert.Contains("PreferredTime", Validate(time: new string('x', 201)).Keys);
        Assert.Equal(["Name", "Email", "Message"], Validate(name: "", email: "bad", message: "").Keys.ToArray());
    }

    [Fact]
    public void Normalizing_trims_strips_control_characters_and_keeps_message_line_breaks()
    {
        var v = InquiryValidator.Normalize(" Question ", " Jane\r\nExample\u0007 ", " a@b.co ", "985\n555 0100", "Sat\nmorning", " Line one\r\nLine two\u0000 ");
        Assert.Equal("Jane Example", v.Name);
        Assert.Equal("a@b.co", v.Email);
        Assert.Equal("985 555 0100", v.Phone);
        Assert.Equal("Sat morning", v.PreferredTime);
        Assert.Equal("Line one\nLine two", v.Message);
    }

    [Fact]
    public void The_delivery_payload_equals_the_shared_fixture()
    {
        var lead = new Lead
        {
            SubmissionId = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e"), CreatedUtc = new DateTime(2026, 12, 10, 18, 22, 5, DateTimeKind.Unspecified),
            Request = LeadRequest.Question, Name = "Jane Example", Email = "jane@example.com", Phone = "985 555 0100", PreferredTime = "", Message = "Is the roof new?",
            ConsentText = "…the line the visitor saw…", SpamReason = "", ListingId = "2024001", ListingAddress = "106 Oak St, Houma, LA 70360", ListingPrice = "$106,000",
            ListingStatus = "Active", IsRental = false, ListingUrl = "https://search.beautifuldayrealty.com/listing/2024001"
        };
        var fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(RepoRoot.Path, "tests", "ListingSearch.Tests", "Fixtures", "lead-intake-v1.json")))!;
        var built = JsonNode.Parse(LeadPayload.Build(lead, "beautifulday"))!;
        Assert.True(JsonNode.DeepEquals(fixture, built), built.ToJsonString());
        lead.Request = LeadRequest.Showing;
        Assert.Equal("showing", JsonNode.Parse(LeadPayload.Build(lead, "beautifulday"))!["request"]!.GetValue<string>());
    }

    [Fact]
    public void Backoff_follows_the_schedule_and_ends_after_eight_attempts()
    {
        Assert.Equal(TimeSpan.FromMinutes(1), LeadBackoff.After(1));
        Assert.Equal(TimeSpan.FromMinutes(5), LeadBackoff.After(2));
        Assert.Equal(TimeSpan.FromHours(12), LeadBackoff.After(7));
        Assert.Null(LeadBackoff.After(8));
    }

    [Fact]
    public void The_fixture_holds_no_token()
    {
        var text = File.ReadAllText(Path.Combine(RepoRoot.Path, "tests", "ListingSearch.Tests", "Fixtures", "lead-intake-v1.json"));
        Assert.DoesNotContain("token", text, StringComparison.OrdinalIgnoreCase);
    }
}
