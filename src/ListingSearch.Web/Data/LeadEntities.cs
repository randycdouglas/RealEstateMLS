namespace ListingSearch.Web.Data;

public static class LeadStatus
{
    public const string New = "New", Spam = "Spam";
}

public static class LeadRequest
{
    public const string Question = "Question", Showing = "Showing";
}

/// <summary>
/// A listing inquiry waiting to be delivered to the brokerage's own site (L8, design 3.2). The row is the queue: saved first, then sent with retry.
/// Never stores a client address. <see cref="ListingAddress"/> is blank when the address is withheld.
/// </summary>
public class Lead
{
    public int Id { get; set; }
    public int TenantId { get; set; }
    public Tenant Tenant { get; set; } = null!;
    /// <summary>Unique; the receiving site stores a submission id once, so a re-send is harmless.</summary>
    public Guid SubmissionId { get; set; }
    public DateTime CreatedUtc { get; set; }

    /// <summary><see cref="LeadStatus"/>.</summary>
    public string Status { get; set; } = LeadStatus.New;
    /// <summary>Blank, honeypot, fast or token.</summary>
    public string SpamReason { get; set; } = "";
    /// <summary><see cref="LeadRequest"/>.</summary>
    public string Request { get; set; } = LeadRequest.Question;

    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
    public string Phone { get; set; } = "";
    public string PreferredTime { get; set; } = "";
    public string Message { get; set; } = "";
    public string ConsentText { get; set; } = "";

    public string ListingId { get; set; } = "";
    public string ListingAddress { get; set; } = "";
    public string ListingPrice { get; set; } = "";
    public string ListingStatus { get; set; } = "";
    public string ListingUrl { get; set; } = "";
    public bool IsRental { get; set; }
    public string SourceCode { get; set; } = "";

    public int Attempts { get; set; }
    public DateTime NextAttemptUtc { get; set; }
    public DateTime? DeliveredUtc { get; set; }
    public DateTime? FailedUtc { get; set; }
    public string LastError { get; set; } = "";
    public string RemoteId { get; set; } = "";
}
