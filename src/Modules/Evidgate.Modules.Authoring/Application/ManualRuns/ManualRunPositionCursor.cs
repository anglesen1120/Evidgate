using System.Globalization;
using System.Text;

namespace Evidgate.Modules.Authoring.Application.ManualRuns;

/// <summary>
/// The opaque <c>cursor</c> of the run detail's case page: the position of the page's last case, Base64URL-encoded so
/// a client cannot read it as a position and hand back something the route never issued. A decoded value must be a
/// positive integer; anything else is the 422 the route answers for a cursor this code did not encode.
/// </summary>
internal static class ManualRunPositionCursor
{
    private const int MaximumLength = 32;

    /// <summary>Encodes the last position of a page as the next page's cursor.</summary>
    /// <param name="position">That case's 1-based position within the run.</param>
    internal static string Encode(int position) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(position.ToString(CultureInfo.InvariantCulture)))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    /// <summary>Decodes a cursor, or answers false for anything this class did not encode.</summary>
    /// <param name="cursor">The raw query value.</param>
    /// <param name="position">The position to seek past on success.</param>
    internal static bool TryDecode(string? cursor, out int position)
    {
        position = 0;
        if (string.IsNullOrEmpty(cursor) || cursor.Length > MaximumLength)
        {
            return false;
        }

        var text = cursor.Replace('-', '+').Replace('_', '/');
        var padded = text.PadRight(text.Length + ((4 - (text.Length % 4)) % 4), '=');

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(padded);
        }
        catch (FormatException)
        {
            return false;
        }

        var decoded = Encoding.UTF8.GetString(bytes);
        return int.TryParse(decoded, NumberStyles.None, CultureInfo.InvariantCulture, out position) && position >= 1;
    }
}
