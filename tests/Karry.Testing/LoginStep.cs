using System.Net;
using System.Text.RegularExpressions;
using System.Web;

namespace Karry.Testing;

/// <summary>A Keycloak login page or the redirect that ended the login.</summary>
public sealed record LoginStep(HttpStatusCode Status, string Html, Uri? Location)
{
    /// <summary>The authorization code when Keycloak redirected back to the app.</summary>
    public string? Code => Location is { } location ? HttpUtility.ParseQueryString(location.Query)["code"] : null;

    /// <summary>The value of a form input of the page (hidden fields carry, e.g., the TOTP secret on the enrolment page).</summary>
    public string? Input(string name)
    {
        var match = Regex.Match(Html, $"<input[^>]*?name=\"{Regex.Escape(name)}\"[^>]*?value=\"([^\"]*)\"", RegexOptions.Singleline);
        return match.Success ? WebUtility.HtmlDecode(match.Groups[1].Value) : null;
    }

    public bool HasInput(string name) => Html.Contains($"name=\"{name}\"", StringComparison.Ordinal);

    /// <summary>The first link of the page whose address contains <paramref name="part"/> (e.g. "reset-credentials").</summary>
    public Uri? Link(string part)
    {
        var match = Regex.Match(Html, $"href=\"([^\"]*{Regex.Escape(part)}[^\"]*)\"", RegexOptions.Singleline);
        if (!match.Success)
        {
            return null;
        }

        var link = WebUtility.HtmlDecode(match.Groups[1].Value);
        return link.StartsWith('/') ? new Uri(link, UriKind.Relative) : new Uri(link);
    }

    internal Uri FormAction() =>
        new(WebUtility.HtmlDecode(Regex.Match(Html, "<form[^>]*?action=\"([^\"]+)\"", RegexOptions.Singleline).Groups[1].Value));
}
