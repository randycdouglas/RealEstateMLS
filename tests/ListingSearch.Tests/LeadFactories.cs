using System.Net;
using System.Text;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using ListingSearch.Web.Data;
using ListingSearch.Web.Common.Leads;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ListingSearch.Tests;

/// <summary>A fake intake site: records every request and answers from a queue (200 with an id once the queue is empty).</summary>
public sealed class RecordingIntakeHandler : HttpMessageHandler
{
    public sealed record Call(string Url, string? Token, string Body);

    private readonly Queue<(HttpStatusCode Status, string Body)> _answers = new();
    private readonly List<Call> _calls = [];
    private int _nextId = 100;

    public IReadOnlyList<Call> Calls { get { lock (_calls) return _calls.ToList(); } }

    public void Enqueue(HttpStatusCode status, string body = "") { lock (_answers) _answers.Enqueue((status, body)); }

    public void Clear() { lock (_calls) _calls.Clear(); lock (_answers) _answers.Clear(); }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        lock (_calls) _calls.Add(new Call(request.RequestUri!.ToString(), request.Headers.TryGetValues("X-Internal-Token", out var values) ? values.First() : null, body));
        (HttpStatusCode Status, string Body) answer;
        lock (_answers) answer = _answers.Count > 0 ? _answers.Dequeue() : (HttpStatusCode.OK, $"{{\"id\": {Interlocked.Increment(ref _nextId)}, \"duplicate\": false}}");
        return new HttpResponseMessage(answer.Status) { Content = new StringContent(answer.Body, Encoding.UTF8, "application/json") };
    }
}

/// <summary>
/// The search site with inquiry forms switched on for the <c>searcher</c> tenant: a settable clock, a recording fake intake site, the search fixture's listings.
/// The worker is off (the base factory), so tests drain by calling <see cref="LeadDrainer"/>.
/// </summary>
public class LeadSiteFactory : SearchFactory, IAsyncLifetime
{
    /// <summary>A recognisable fake token, 40 characters. Not a credential.</summary>
    public const string FakeIntakeToken = "fake-intake-token-0123456789-abcdefghij";
    public const string IntakeUrl = "https://intake.example.test/internal/leads/listing";
    public const string PrivacyUrl = "https://www.example.test/privacy";

    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(SearchFixture.Now));
    public RecordingIntakeHandler Intake { get; } = new();
    public SearchFixture Data { get; private set; } = null!;
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _logs = new();
    public IReadOnlyCollection<string> Logs => _logs.ToArray();

    protected override IDictionary<string, string?> Settings
    {
        get
        {
            var settings = new Dictionary<string, string?>(base.Settings)
            {
                ["Leads:searcher:IntakeUrl"] = IntakeUrl,
                ["Leads:searcher:Token"] = FakeIntakeToken,
                ["Leads:searcher:PrivacyUrl"] = PrivacyUrl,
            };
            foreach (var (key, value) in ExtraSettings) settings[key] = value;
            return settings;
        }
    }

    protected virtual IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<TimeProvider>(Clock);
            services.AddLogging(b => b.AddProvider(new CapturingLoggerProvider(_logs)));
            services.AddHttpClient(HttpLeadSender.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => Intake);
        });
    }

    public async Task InitializeAsync() => Data = await SearchFixture.CreateAsync(this);

    Task IAsyncLifetime.DisposeAsync() => Task.CompletedTask;

    public HttpClient Client() => ClientFor(SearchFixture.Host);

    public Task<List<Lead>> LeadsAsync() => WithDbAsync(db => db.Leads.AsNoTracking().OrderBy(l => l.Id).ToListAsync());

    public async Task<LeadDrainResult> DrainAsync(int max = 50)
    {
        await using var scope = Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<LeadDrainer>().DrainAsync(max);
    }

    public Task<int> CleanupAsync() => Services.GetRequiredService<LeadDrainer>().CleanupAsync();

    /// <summary>A listing page, parsed.</summary>
    public static async Task<IHtmlDocument> PageAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        return new HtmlParser().ParseDocument(await response.Content.ReadAsStringAsync());
    }

    public static readonly Dictionary<string, string> ValidFields = new()
    {
        ["Name"] = "Jane Example", ["Email"] = "jane@example.com", ["Phone"] = "985 555 0100", ["Request"] = "Question", ["PreferredTime"] = "", ["Message"] = "Is the roof new?"
    };

    /// <summary>Gets the listing page, waits <paramref name="wait"/> on the fake clock (default 5 seconds), then posts the rendered form with <paramref name="fields"/> laid over its own hidden values.</summary>
    public async Task<HttpResponseMessage> PostInquiryAsync(HttpClient client, string listingId = "FX-007", IDictionary<string, string>? fields = null, TimeSpan? wait = null,
        IDictionary<string, string>? hidden = null, bool withAntiforgery = true)
    {
        var doc = await PageAsync(client, "/listing/" + listingId);
        var form = doc.QuerySelectorAll("form").OfType<IHtmlFormElement>().Single(f => f.Method.Equals("post", StringComparison.OrdinalIgnoreCase));
        var values = new Dictionary<string, string>();
        foreach (var input in form.QuerySelectorAll("input[type=hidden]")) values[input.GetAttribute("name")!] = input.GetAttribute("value") ?? "";
        if (!withAntiforgery) values.Remove("__RequestVerificationToken");
        foreach (var (key, value) in fields ?? ValidFields) values[key] = value;
        foreach (var (key, value) in hidden ?? new Dictionary<string, string>()) values[key] = value;
        Clock.Advance(wait ?? TimeSpan.FromSeconds(5));
        var action = form.GetAttribute("action")!;
        var hash = action.IndexOf('#');
        if (hash >= 0) action = action[..hash];
        return await client.PostAsync(action, new FormUrlEncodedContent(values));
    }
}

/// <summary>Collects every log line (category, level and formatted message) so a test can prove a secret never reached the logs.</summary>
public sealed class CapturingLoggerProvider(System.Collections.Concurrent.ConcurrentQueue<string> lines) : Microsoft.Extensions.Logging.ILoggerProvider
{
    public Microsoft.Extensions.Logging.ILogger CreateLogger(string categoryName) => new Capture(categoryName, lines);
    public void Dispose() { }

    private sealed class Capture(string category, System.Collections.Concurrent.ConcurrentQueue<string> lines) : Microsoft.Extensions.Logging.ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            lines.Enqueue($"{category} {logLevel}: {formatter(state, exception)} {exception}");
    }
}
