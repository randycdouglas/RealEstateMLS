namespace ListingSearch.Web.Listings.Reso;

/// <summary>The feed could not be read. Messages carry the status and the path, never a header, a query value or a token.</summary>
public class FeedException(string message) : Exception(message);

/// <summary>The source is not configured well enough to ask the feed anything; the message names the configuration key, never its value.</summary>
public sealed class FeedConfigurationException(string message) : FeedException(message);

/// <summary><c>Sources:{code}:MaxRequestsPerDay</c> was reached. The pass stops, records this text in <c>SyncRun.Error</c>, and resumes the next UTC day (LS 5.5).</summary>
public sealed class FeedRequestCapException(string message) : FeedException(message);
