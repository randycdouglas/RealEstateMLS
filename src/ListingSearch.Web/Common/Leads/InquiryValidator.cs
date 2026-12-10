using System.Text.RegularExpressions;
using ListingSearch.Web.Data;

namespace ListingSearch.Web.Common.Leads;

/// <summary>What a visitor typed into the inquiry form, after normalizing.</summary>
public sealed record InquiryValues(string Request, string Name, string Email, string Phone, string PreferredTime, string Message);

/// <summary>Normalizes and validates the inquiry form (L8 design 3.3). Pure; messages say how to fix the problem. Wording follows the BeautifulDayRealty lead forms.</summary>
public static partial class InquiryValidator
{
    public const int NameMax = 200, EmailMax = 200, PhoneMax = 50, PreferredTimeMax = 200, MessageMax = 4000;
    /// <summary>A reserved 555-01xx number.</summary>
    public const string PhoneExample = "985 555 0100";

    [GeneratedRegex(@"[\r\n\u0085  ]+")]
    private static partial Regex LineBreaks();

    [GeneratedRegex(@"[\p{Cc}\p{Cf}-[\r\n\t]]")]
    private static partial Regex Controls();

    [GeneratedRegex(@"^[0-9 +\-().xX]+$")]
    private static partial Regex PhoneChars();

    [GeneratedRegex(@"^[^@\s,;]+@[^@\s,;]+\.[^@\s,;]+$")]
    private static partial Regex EmailShape();

    public static string Single(string? value) => Controls().Replace(LineBreaks().Replace(value ?? "", " "), "").Trim();

    public static string Multi(string? value) => Controls().Replace((value ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim(), "");

    public static InquiryValues Normalize(string? request, string? name, string? email, string? phone, string? preferredTime, string? message) =>
        new(Single(request), Single(name), Single(email), Single(phone), Single(preferredTime), Multi(message));

    /// <summary>Field id to message, in form order. Empty when the values are acceptable. Ids: Name, Email, Phone, Request, PreferredTime, Message.</summary>
    public static Dictionary<string, string> Validate(InquiryValues v)
    {
        var found = new Dictionary<string, string>();
        void Add(string id, string message) => found.TryAdd(id, message);

        if (v.Name.Length == 0) Add("Name", "Enter your name.");
        else if (v.Name.Length > NameMax) Add("Name", $"Name must be {NameMax} characters or fewer.");

        if (v.Email.Length > EmailMax) Add("Email", $"Email must be {EmailMax} characters or fewer.");
        else if (v.Email.Length > 0 && !EmailShape().IsMatch(v.Email)) Add("Email", "Enter an email address in the format name@example.com.");

        if (v.Phone.Length > PhoneMax) Add("Phone", $"Phone must be {PhoneMax} characters or fewer.");
        else if (v.Phone.Length > 0 && !IsPhone(v.Phone)) Add("Phone", $"Enter a phone number, such as {PhoneExample}.");

        if (v.Request is not (LeadRequest.Question or LeadRequest.Showing)) Add("Request", "Choose one of the listed options.");

        if (v.PreferredTime.Length > PreferredTimeMax) Add("PreferredTime", $"Preferred day and time must be {PreferredTimeMax} characters or fewer.");

        if (v.Message.Length == 0 && v.Request == LeadRequest.Question) Add("Message", "Enter a message.");
        else if (v.Message.Length > MessageMax) Add("Message", $"Message must be {MessageMax} characters or fewer.");

        if (v.Email.Length == 0 && v.Phone.Length == 0) Add("Email", "Enter an email address or a phone number so we can reply.");

        var order = new[] { "Name", "Email", "Phone", "Request", "PreferredTime", "Message" };
        return order.Where(found.ContainsKey).ToDictionary(id => id, id => found[id]);
    }

    /// <summary>At least seven digits and no character other than digits, space, + - ( ) . and x.</summary>
    public static bool IsPhone(string value) => PhoneChars().IsMatch(value) && value.Count(char.IsAsciiDigit) >= 7;
}
