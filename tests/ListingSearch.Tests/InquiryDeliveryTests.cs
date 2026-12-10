using System.Net;
using ListingSearch.Web.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ListingSearch.Tests;

public class InquiryDeliveryTests : IClassFixture<LeadSiteFactory>
{
    private readonly LeadSiteFactory _f;

    public InquiryDeliveryTests(LeadSiteFactory factory) => _f = factory;

    /// <summary>Starts each test with an empty queue and a quiet fake intake site.</summary>
    private async Task ResetAsync()
    {
        _f.Intake.Clear();
        await _f.WithDbAsync(async db => await db.Leads.ExecuteDeleteAsync());
    }

    private async Task<Lead> PostOneAsync(string name = "Queued Visitor")
    {
        var fields = new Dictionary<string, string>(LeadSiteFactory.ValidFields) { ["Name"] = name };
        Assert.Equal(HttpStatusCode.Redirect, (await _f.PostInquiryAsync(_f.Client(), "FX-007", fields)).StatusCode);
        return Assert.Single(await _f.LeadsAsync(), l => l.Name == name);
    }

    private async Task<Lead> ReloadAsync(int id) => Assert.Single(await _f.LeadsAsync(), l => l.Id == id);

    [Fact]
    public async Task A_503_then_a_200_retries_after_a_minute_and_is_delivered_on_the_second_attempt()
    {
        await ResetAsync();
        var lead = await PostOneAsync();
        _f.Intake.Enqueue(HttpStatusCode.ServiceUnavailable);

        Assert.Equal(new Web.Common.Leads.LeadDrainResult(0, 1, 0), await _f.DrainAsync());
        var after = await ReloadAsync(lead.Id);
        Assert.Equal((1, null), (after.Attempts, after.DeliveredUtc));
        Assert.Equal("HTTP 503", after.LastError);

        Assert.Equal(0, (await _f.DrainAsync()).Sent);   // not due yet
        _f.Clock.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(1, (await _f.DrainAsync()).Sent);
        after = await ReloadAsync(lead.Id);
        Assert.Equal(2, after.Attempts);
        Assert.NotNull(after.DeliveredUtc);
        Assert.Equal("", after.LastError);
        Assert.Equal(2, _f.Intake.Calls.Count);
    }

    [Fact]
    public async Task A_404_is_retried_like_any_other_not_ready_answer()
    {
        await ResetAsync();
        var lead = await PostOneAsync();
        _f.Intake.Enqueue(HttpStatusCode.NotFound);
        await _f.DrainAsync();
        var after = await ReloadAsync(lead.Id);
        Assert.Null(after.FailedUtc);
        Assert.Equal(1, after.Attempts);
        _f.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(1, (await _f.DrainAsync()).Sent);
    }

    [Fact]
    public async Task A_400_gives_up_at_once_and_records_the_reason()
    {
        await ResetAsync();
        var lead = await PostOneAsync();
        _f.Intake.Enqueue(HttpStatusCode.BadRequest, "{\"error\":\"Enter your name.\"}");
        await _f.DrainAsync();
        var after = await ReloadAsync(lead.Id);
        Assert.NotNull(after.FailedUtc);
        Assert.Null(after.DeliveredUtc);
        Assert.Contains("Enter your name.", after.LastError);
        _f.Clock.Advance(TimeSpan.FromDays(2));
        await _f.DrainAsync();
        Assert.Single(_f.Intake.Calls);
    }

    [Fact]
    public async Task Eight_failures_give_up_and_the_lead_is_kept()
    {
        await ResetAsync();
        var lead = await PostOneAsync();
        for (var i = 0; i < 8; i++) _f.Intake.Enqueue(HttpStatusCode.InternalServerError);
        for (var i = 0; i < 8; i++)
        {
            await _f.DrainAsync();
            _f.Clock.Advance(TimeSpan.FromHours(25));
        }
        var after = await ReloadAsync(lead.Id);
        Assert.Equal(8, after.Attempts);
        Assert.NotNull(after.FailedUtc);
        Assert.Null(after.DeliveredUtc);
        Assert.Equal(8, _f.Intake.Calls.Count);
        await _f.DrainAsync();
        Assert.Equal(8, _f.Intake.Calls.Count);
    }

    [Fact]
    public async Task The_token_never_appears_in_the_stored_error_the_diagnostics_or_the_logs()
    {
        await ResetAsync();
        var lead = await PostOneAsync();
        _f.Intake.Enqueue(HttpStatusCode.BadGateway, LeadSiteFactory.FakeIntakeToken);
        await _f.DrainAsync();
        Assert.DoesNotContain(LeadSiteFactory.FakeIntakeToken, (await ReloadAsync(lead.Id)).LastError);

        using var request = new HttpRequestMessage(HttpMethod.Get, "/internal/diag");
        request.Headers.Add("X-Internal-Token", SearchFactory.TestToken);
        var diag = await (await _f.Client().SendAsync(request)).Content.ReadAsStringAsync();
        Assert.DoesNotContain(LeadSiteFactory.FakeIntakeToken, diag);
        Assert.Contains("leads searcher: configured yes, waiting 1, gave up 0, last delivered never", diag);
        Assert.DoesNotContain(_f.Logs, line => line.Contains(LeadSiteFactory.FakeIntakeToken));
    }

    [Fact]
    public async Task The_diagnostics_count_waiting_given_up_and_the_last_delivery()
    {
        await ResetAsync();
        await PostOneAsync();
        await _f.DrainAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/internal/diag");
        request.Headers.Add("X-Internal-Token", SearchFactory.TestToken);
        var diag = await (await _f.Client().SendAsync(request)).Content.ReadAsStringAsync();
        Assert.Matches(@"leads searcher: configured yes, waiting 0, gave up 0, last delivered 2026-\d\d-\d\d \d\d:\d\d:\d\dZ", diag);
        Assert.Contains("leads elsewhere: configured no, waiting 0, gave up 0, last delivered never", diag);
    }

    [Fact]
    public async Task The_run_endpoint_needs_the_job_token_and_drains_up_to_fifty()
    {
        await ResetAsync();
        await PostOneAsync();
        var client = _f.Client();
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/internal/run/leads", null)).StatusCode);
        using var wrong = new HttpRequestMessage(HttpMethod.Post, "/internal/run/leads");
        wrong.Headers.Add("X-Internal-Token", "wrong-token-wrong-token-wrong-token-1234");
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(wrong)).StatusCode);
        Assert.Empty(_f.Intake.Calls);

        using var right = new HttpRequestMessage(HttpMethod.Post, "/internal/run/leads");
        right.Headers.Add("X-Internal-Token", SearchFactory.TestToken);
        var response = await client.SendAsync(right);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("sent: 1, failed: 0, remaining: 0\n", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Cleanup_removes_delivered_leads_after_30_days_and_given_up_ones_after_90()
    {
        await ResetAsync();
        var now = _f.Clock.GetUtcNow().UtcDateTime;
        await _f.WithDbAsync(async db =>
        {
            var tenantId = await db.Tenants.Where(t => t.Key == "searcher").Select(t => t.Id).SingleAsync();
            Lead Make(string name, DateTime? delivered, DateTime? failed) => new()
            {
                TenantId = tenantId, SubmissionId = Guid.NewGuid(), CreatedUtc = now.AddDays(-100), Name = name, Email = "a@b.co", Message = "m", ListingId = "FX-007",
                NextAttemptUtc = now.AddDays(-100), DeliveredUtc = delivered, FailedUtc = failed
            };
            db.Leads.AddRange(
                Make("delivered-old", now.AddDays(-31), null), Make("delivered-new", now.AddDays(-29), null),
                Make("failed-old", null, now.AddDays(-91)), Make("failed-new", null, now.AddDays(-89)), Make("waiting", null, null));
            await db.SaveChangesAsync();
            return 0;
        });
        Assert.Equal(2, await _f.CleanupAsync());
        Assert.Equal(["delivered-new", "failed-new", "waiting"], (await _f.LeadsAsync()).Select(l => l.Name).Order().ToList());
    }
}

public class InquiryRateLimitTests : IClassFixture<InquiryRateLimitTests.Factory>
{
    public sealed class Factory : LeadSiteFactory
    {
        protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?> { ["Leads:RateLimit:Permits"] = "5" };
    }

    private readonly Factory _f;

    public InquiryRateLimitTests(Factory factory) => _f = factory;

    [Fact]
    public async Task The_sixth_post_from_one_address_is_a_429_and_page_views_are_never_limited()
    {
        var client = _f.Client();
        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.Redirect, (await _f.PostInquiryAsync(client, "FX-007", new Dictionary<string, string>(LeadSiteFactory.ValidFields) { ["Name"] = "Rate " + i })).StatusCode);
        var sixth = await _f.PostInquiryAsync(client, "FX-007", new Dictionary<string, string>(LeadSiteFactory.ValidFields) { ["Name"] = "Rate 6" });
        Assert.Equal(HttpStatusCode.TooManyRequests, sixth.StatusCode);
        Assert.Equal("600", sixth.Headers.GetValues("Retry-After").Single());
        Assert.Equal("no-store", sixth.Headers.CacheControl!.ToString());
        Assert.Equal(5, (await _f.LeadsAsync()).Count);

        for (var i = 0; i < 10; i++) Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/listing/FX-007")).StatusCode);
    }
}

public class InquiryLeakTests : IClassFixture<InquiryLeakTests.Factory>
{
    /// <summary>Only the second tenant has delivery switched on.</summary>
    public sealed class Factory : LeadSiteFactory
    {
        protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>
        {
            ["Leads:searcher:IntakeUrl"] = "",
            ["Leads:elsewhere:IntakeUrl"] = LeadSiteFactory.IntakeUrl,
            ["Leads:elsewhere:Token"] = LeadSiteFactory.FakeIntakeToken,
        };
    }

    private readonly Factory _f;

    public InquiryLeakTests(Factory factory) => _f = factory;

    [Fact]
    public async Task One_tenants_lead_is_invisible_to_another_tenants_scope_and_is_never_delivered_by_the_others_settings()
    {
        var (a, b) = await _f.WithDbAsync(async db => (
            await db.Tenants.Where(t => t.Key == "searcher").Select(t => t.Id).SingleAsync(),
            await db.Tenants.Where(t => t.Key == "elsewhere").Select(t => t.Id).SingleAsync()));
        var factory = _f.Services.GetRequiredService<IDbContextFactory<SearchDbContext>>();
        await using (var db = await factory.CreateForTenantAsync(a))
        {
            db.Leads.Add(new Lead { TenantId = a, SubmissionId = Guid.NewGuid(), CreatedUtc = _f.Clock.GetUtcNow().UtcDateTime, NextAttemptUtc = _f.Clock.GetUtcNow().UtcDateTime, Name = "Tenant A lead", Email = "a@b.co", Message = "m", ListingId = "FX-007" });
            await db.SaveChangesAsync();
        }
        await using (var scoped = await factory.CreateForTenantAsync(b)) Assert.Empty(await scoped.Leads.ToListAsync());
        await using (var scoped = await factory.CreateForTenantAsync(a)) Assert.Single(await scoped.Leads.ToListAsync());
        await using (var none = await factory.CreateDbContextAsync()) Assert.Empty(await none.Leads.ToListAsync());

        // Tenant B is configured, tenant A is not: A's lead is skipped without counting and nothing is sent.
        var result = await _f.DrainAsync();
        Assert.Equal(new Web.Common.Leads.LeadDrainResult(0, 0, 0), result);
        Assert.Empty(_f.Intake.Calls);
        var lead = Assert.Single(await _f.LeadsAsync());
        Assert.Equal((0, null), (lead.Attempts, lead.DeliveredUtc));
    }
}
