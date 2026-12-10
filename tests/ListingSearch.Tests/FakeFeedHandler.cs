using System.Net;
using System.Text;

namespace ListingSearch.Tests;

/// <summary>
/// A fake feed for the Spark tests: serves the hand-written fixtures under <c>Fixtures/roam</c> by request shape and fails any request it does not expect,
/// so no test can reach the network. Records every request. <see cref="Override"/> intercepts a request first (return null to fall through).
/// </summary>
public sealed class FakeFeedHandler : HttpMessageHandler
{
    public static readonly string FixtureFolder = Path.Combine(RepoRoot.Path, "tests", "ListingSearch.Tests", "Fixtures", "roam");

    public sealed record Seen(string Url, string Path, string Query, string? AuthorizationScheme, string? AuthorizationParameter, string? Accept, string? UserAgent);

    public List<Seen> Requests { get; } = [];
    public Func<HttpRequestMessage, int, HttpResponseMessage?>? Override { get; set; }

    public static string Fixture(string name) => File.ReadAllText(Path.Combine(FixtureFolder, name));

    public static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        Requests.Add(new Seen(uri.ToString(), uri.AbsolutePath, Uri.UnescapeDataString(uri.Query), request.Headers.Authorization?.Scheme, request.Headers.Authorization?.Parameter,
            request.Headers.Accept.ToString(), request.Headers.UserAgent.ToString()));
        cancellationToken.ThrowIfCancellationRequested();

        if (Override?.Invoke(request, Requests.Count) is { } overridden) return Task.FromResult(overridden);
        if (uri.Host != "replication.sparkapi.com") throw new InvalidOperationException("Unexpected host in a test: " + uri.Host);

        var query = Uri.UnescapeDataString(uri.Query);
        var path = uri.AbsolutePath;
        if (path.EndsWith("/$metadata", StringComparison.Ordinal))
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Fixture("metadata.xml"), Encoding.UTF8, "application/xml") });
        if (path.EndsWith("/OpenHouse", StringComparison.Ordinal))
            return Task.FromResult(Json(Fixture("openhouse-page1.json")));
        if (path.EndsWith("/Property", StringComparison.Ordinal))
        {
            var keysOnly = query.Contains("$select=ListingKey&", StringComparison.Ordinal) || query.EndsWith("$select=ListingKey", StringComparison.Ordinal);
            var second = query.Contains(keysOnly ? "EXAMPLE-KEYS-2" : "EXAMPLE-PAGE-2", StringComparison.Ordinal);
            var file = keysOnly ? (second ? "keys-page2.json" : "keys-page1.json") : (second ? "property-page2.json" : "property-page1.json");
            return Task.FromResult(Json(Fixture(file)));
        }
        throw new InvalidOperationException("Unexpected request in a test: " + uri);
    }
}
