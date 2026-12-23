using System.Text;
using System.Text.RegularExpressions;

namespace Evidgate.Modules.Identity.Domain;

/// <summary>
/// The one email normalisation rule of 02.1.2 §5 ("emails normalised
/// <c>lower(trim())</c> before compare") and the shape it may take.
/// <para>
/// Deliberately ASCII-only: the column check constraint of 0011 is
/// <c>invited_email = lower(invited_email)</c>, and PostgreSQL's <c>lower()</c> is
/// locale-aware while .NET's <c>ToLowerInvariant</c> is not — for a non-ASCII
/// address the two could disagree and the insert would be refused by the database.
/// The API therefore accepts only the printable ASCII subset of RFC 5322 that
/// every provider issues, which makes the two definitions agree by construction.
/// (An internationalised domain name is sent punycoded; that is what the providers
/// report too.)
/// </para>
/// </summary>
internal static class InviteEmail
{
    /// <summary>
    /// A conservative <c>local@domain</c> shape: printable ASCII, at least one dot in
    /// the domain, no whitespace, no consecutive dots in the domain part.
    /// </summary>
    internal const string Shape =
        """^[A-Za-z0-9!#$%&'*+/=?^_`{|}~-]+(?:\.[A-Za-z0-9!#$%&'*+/=?^_`{|}~-]+)*@[A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?(?:\.[A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?)+$""";

    /// <summary>The 320-character limit of RFC 5321 for the whole address.</summary>
    internal const int MaxLength = 320;

    private static readonly Regex ShapePattern = new(Shape, RegexOptions.Compiled);

    /// <summary>
    /// True when the address is well-formed <em>after</em> normalisation: the caller may
    /// send surrounding whitespace or mixed case, because both are removed before the
    /// stored value is compared (02.1.2 §5) — so the raw string is not what the shape
    /// describes.
    /// </summary>
    internal static bool IsValid(string email) => ShapePattern.IsMatch(email.Trim());

    /// <summary>The stored, comparable form: trimmed and lowercased (idempotent).</summary>
    internal static string Normalize(string email) =>
        email.Trim().ToLowerInvariant();

    /// <summary>
    /// The address form the e-mail sign-in link accepts: NFKC-folded, shape-checked, trimmed and lowercased,
    /// and at most 254 characters. A fullwidth or compatibility form of a valid address is accepted and lands
    /// on the stored form; quotes, commas and control characters are refused by the shape.
    /// </summary>
    /// <param name="email">The raw address from the request body.</param>
    /// <param name="normalised">The comparable form when the result is true.</param>
    /// <returns>Whether <paramref name="email"/> is a usable sign-in address.</returns>
    internal static bool TryNormalizeForLogin(string? email, out string normalised)
    {
        normalised = string.Empty;

        if (string.IsNullOrEmpty(email))
        {
            return false;
        }

        // NFKC first so a compatibility character (fullwidth ASCII, a superscript) is judged as the address
        // it means; the shape pattern is ASCII-only and the stored form must stay comparable with user.email.
        string folded;
        try
        {
            folded = email.Normalize(NormalizationForm.FormKC);
        }
        catch (ArgumentException)
        {
            // A lone surrogate or U+FFFE: not an address, and not a server fault.
            return false;
        }

        if (!IsValid(folded))
        {
            return false;
        }

        var candidate = Normalize(folded);

        // RFC 5321's forward-path limit for the whole address: a 254-character address is the longest one a
        // mail system must accept, so the route refuses anything longer before it reaches the store.
        if (candidate.Length > MaxLoginLength)
        {
            return false;
        }

        normalised = candidate;
        return true;
    }

    /// <summary>Longest normalised address the sign-in route accepts (RFC 5321 forward-path limit).</summary>
    internal const int MaxLoginLength = 254;
}
