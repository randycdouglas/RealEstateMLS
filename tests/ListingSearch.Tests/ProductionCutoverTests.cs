using System.Net;
using AngleSharp.Html.Parser;
using ListingSearch.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace ListingSearch.Tests;

/// <summary>Passes the request through to the fake feed, but holds the first listing request until the test releases it.</summary>
internal sealed class GatedFeedHandler : DelegatingHandler
{
    public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _held;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri!.AbsolutePath.EndsWith("/Property", StringComparison.Ordinal) && Interlocked.Increment(ref _held) == 1)
        {
            Entered.TrySetResult();
            await Gate.Task;
        }
        return await base.SendAsync(request, cancellationToken);
    }
}

/// <summary>The switch-over on the production host (L10-S): the tracked production settings, the real sync pipeline, the feed faked at the HTTP layer, fake tokens only.</summary>
public sealed class ProductionCutoverTests
{
    private static Dictionary<string, string?> Settings(bool token) => new()
    {
        ["Sources:roam:MediaHosts:0"] = "photos.example.com",
        ["Cutover:MinListings"] = "3",
        ["Sources:roam:AccessToken"] = token ? ResoProviderTests.FakeToken : ""
    };

    [Fact]
    public async Task Without_a_token_the_site_still_shows_the_sample_listings_and_diag_says_it_is_waiting()
    {
        using var factory = new ProductionSearchFactory(Settings(token: false), feed: new FakeFeedHandler());
        await factory.SyncAsync();
        var client = factory.ClientFor();
        var page = new HtmlParser().ParseDocument(await client.GetStringAsync("/search"));
        Assert.NotNull(page.QuerySelector(".sample-banner"));
        var diag = await factory.DiagAsync(client);
        Assert.Contains("cutover: beautifulday -> roam: waiting for token", diag);
        Assert.Contains("enabled no", diag.Split('\n').Single(l => l.StartsWith("source roam:")));
    }

    [Fact]
    public async Task With_a_token_one_sync_switches_the_site_to_the_ROAM_listings()
    {
        using var factory = new ProductionSearchFactory(Settings(token: true), feed: new FakeFeedHandler());
        await factory.SyncAsync();
        var client = factory.ClientFor();
        var response = await client.GetAsync("/search");
        Assert.Equal("noindex, nofollow", string.Join(", ", response.Headers.GetValues("X-Robots-Tag")));
        var page = new HtmlParser().ParseDocument(await response.Content.ReadAsStringAsync());
        Assert.Null(page.QuerySelector(".sample-banner"));
        var cards = page.QuerySelectorAll(".listing-card").ToList();
        Assert.NotEmpty(cards);
        Assert.Contains("Source: ROAM MLS", cards.First().TextContent);
        Assert.Equal(1, page.QuerySelectorAll(".compliance-footer__updated").Length);
        Assert.Equal(1, page.QuerySelectorAll(".compliance-footer").First().TextContent.Split("non-commercial").Length - 1);

        var diag = await factory.DiagAsync(client);
        Assert.Matches(@"cutover: beautifulday -> roam: switched \(\d+ listings\)", diag);
        Assert.Contains("enabled yes", diag.Split('\n').Single(l => l.StartsWith("source roam:")));
        Assert.DoesNotContain(ResoProviderTests.FakeToken, diag);
    }

    [Fact]
    public async Task A_failed_first_pass_shows_the_error_line_keeps_the_sample_and_never_leaks_the_token()
    {
        var feed = new FakeFeedHandler { Override = (_, _) => new HttpResponseMessage(HttpStatusCode.InternalServerError) };
        using var factory = new ProductionSearchFactory(Settings(token: true), feed: feed);
        await factory.SyncAsync();
        var client = factory.ClientFor();
        var diag = await factory.DiagAsync(client);
        Assert.Contains("source roam error: ", diag);
        Assert.Contains("cutover: beautifulday -> roam: loading", diag);
        Assert.DoesNotContain(ResoProviderTests.FakeToken, diag);
        Assert.NotNull(new HtmlParser().ParseDocument(await client.GetStringAsync("/search")).QuerySelector(".sample-banner"));
    }

    [Fact]
    public async Task The_sync_endpoint_runs_a_held_pass_to_completion_through_the_cutover_cycle()
    {
        var gated = new GatedFeedHandler { InnerHandler = new FakeFeedHandler() };
        using var factory = new ProductionSearchFactory(Settings(token: true), feed: gated);
        var client = factory.ClientFor();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/internal/run/sync");
        request.Headers.Add("X-Internal-Token", SearchFactory.TestToken);
        var call = client.SendAsync(request);
        await gated.Entered.Task.WaitAsync(TimeSpan.FromSeconds(60));
        gated.Gate.SetResult();
        Assert.Equal(HttpStatusCode.OK, (await call).StatusCode);

        var deadline = DateTime.UtcNow.AddSeconds(60);
        bool done;
        do
        {
            await Task.Delay(250);
            done = await factory.WithDbAsync(db => db.ListingSources.Where(s => s.Code == "roam" && s.LastSuccessfulSyncUtc != null).AnyAsync());
        } while (!done && DateTime.UtcNow < deadline);
        Assert.True(done, "The pass did not finish.");
    }
}
