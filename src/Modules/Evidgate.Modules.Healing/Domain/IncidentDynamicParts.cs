using System.Text;

namespace Evidgate.Modules.Healing.Domain;

/// <summary>
/// Replaces the parts of a value that change from run to run (generated ids, UUIDs, hashes, numbers) with one
/// placeholder. Part of fingerprint <c>fp1</c>, so frozen: a changed rule is a new fingerprint version.
/// </summary>
/// <remarks>One linear pass and no regular expression: a match time limit would make the result depend on load.</remarks>
internal static class IncidentDynamicParts
{
    private const string Placeholder = "{n}";
    private const int MinHexRun = 8;
    private const int MaxIdSuffix = 16;
    private const int UuidLength = 36;

    /// <summary>
    /// The value with its dynamic parts replaced. <paramref name="joinNumbers"/> reads <c>1.5</c> and
    /// <c>1,250</c> as one number, for free text.
    /// </summary>
    internal static string Replace(string value, bool joinNumbers = false)
    {
        ArgumentNullException.ThrowIfNull(value);
        var output = new StringBuilder(value.Length);
        var at = 0;
        while (at < value.Length)
        {
            var length = GeneratedId(value, at);
            if (length == 0)
            {
                length = Uuid(value, at);
            }

            if (length > 0)
            {
                AppendNumber(output, joinNumbers);
                at += length;
            }
            else if (char.IsAsciiLetterOrDigit(value[at]))
            {
                var end = at + 1;
                while (end < value.Length && char.IsAsciiLetterOrDigit(value[end]))
                {
                    end++;
                }

                AppendRun(output, value.AsSpan(at, end - at), joinNumbers);
                at = end;
            }
            else
            {
                output.Append(value[at++]);
            }
        }

        return output.ToString();
    }

    private static void AppendRun(StringBuilder output, ReadOnlySpan<char> run, bool joinNumbers)
    {
        if (run.Length >= MinHexRun && IsHexWithDigit(run))
        {
            AppendNumber(output, joinNumbers);
            return;
        }

        for (var i = 0; i < run.Length;)
        {
            if (!char.IsAsciiDigit(run[i]))
            {
                output.Append(run[i++]);
                continue;
            }

            while (i < run.Length && char.IsAsciiDigit(run[i]))
            {
                i++;
            }

            AppendNumber(output, joinNumbers);
        }
    }

    private static void AppendNumber(StringBuilder output, bool joinNumbers)
    {
        // A separator between two numbers folds into the placeholder already written.
        if (joinNumbers && output.Length > Placeholder.Length && output[^1] is '.' or ','
            && output[^2] == '}' && output[^3] == 'n' && output[^4] == '{')
        {
            output.Length--;
            return;
        }

        output.Append(Placeholder);
    }

    private static bool IsHexWithDigit(ReadOnlySpan<char> run)
    {
        var digit = false;
        foreach (var c in run)
        {
            if (!char.IsAsciiHexDigit(c))
            {
                return false;
            }

            digit |= char.IsAsciiDigit(c);
        }

        return digit;
    }

    /// <summary>The length of a framework id such as <c>:r3:</c>, <c>«r3»</c> or <c>_r_3_</c> (also CSS-escaped), else 0.</summary>
    private static int GeneratedId(string value, int at)
    {
        var i = SkipEscape(value, at);
        if (i + 2 >= value.Length)
        {
            return 0;
        }

        var open = value[i];
        var close = open switch { ':' => ':', '«' => '»', '_' => '_', _ => '\0' };
        if (close == '\0' || value[i + 1] is not ('r' or 'R') || (open == '_' && value[i + 2] != '_'))
        {
            return 0;
        }

        i += open == '_' ? 3 : 2;
        var start = i;
        var digit = false;
        while (i < value.Length && i - start <= MaxIdSuffix && IsBase32(value[i]))
        {
            digit |= char.IsAsciiDigit(value[i]);
            i++;
        }

        // Two letters are a normal counter value; a longer word needs a digit outside «», or ":root:" reads as an id.
        var size = i - start;
        if (size is 0 or > MaxIdSuffix || (open != '«' && size > 2 && !digit))
        {
            return 0;
        }

        i = SkipEscape(value, i);
        return i < value.Length && value[i] == close ? i + 1 - at : 0;
    }

    private static int SkipEscape(string value, int at) => at < value.Length && value[at] == '\\' ? at + 1 : at;

    private static bool IsBase32(char c) => char.IsAsciiDigit(c) || (char.ToLowerInvariant(c) is >= 'a' and <= 'v');

    private static int Uuid(string value, int at)
    {
        var end = at + UuidLength;
        if (end > value.Length
            || (at > 0 && char.IsAsciiLetterOrDigit(value[at - 1]))
            || (end < value.Length && char.IsAsciiLetterOrDigit(value[end])))
        {
            return 0;
        }

        for (var i = 0; i < UuidLength; i++)
        {
            var c = value[at + i];
            if (i is 8 or 13 or 18 or 23 ? c != '-' : !char.IsAsciiHexDigit(c))
            {
                return 0;
            }
        }

        return UuidLength;
    }
}
