using System.Text;

namespace Evidgate.Modules.Healing.Domain;

/// <summary>
/// The part of an error's first line that enters fingerprint <c>fp1</c>: for a recognised class only the matcher or
/// call name, so messages, urls and translations stay out; for <c>other</c> the whole line without its dynamic parts.
/// </summary>
internal static class IncidentErrorHead
{
    internal static string? From(string? errorText, string errorClass)
    {
        if (errorText is null)
        {
            return null;
        }

        var line = IncidentErrorText.FirstLine(errorText);
        var head = errorClass == IncidentErrorClassifier.Other
            ? CollapseSpaces(IncidentDynamicParts.Replace(line, joinNumbers: true))
            : Recognised(line);
        return string.IsNullOrEmpty(head) ? null : head;
    }

    private static string? Recognised(string line)
    {
        var rest = line.AsSpan().TrimStart();
        while (SkipErrorName(ref rest))
        {
            // "Error: locator.click: Error: …" names the call after the first prefix.
        }

        return rest.StartsWith("expect(") ? Matcher(rest) : Call(rest);
    }

    private static bool SkipErrorName(ref ReadOnlySpan<char> rest)
    {
        var name = Letters(rest);
        if (!rest[..name].EndsWith("Error") || !rest[name..].StartsWith(": "))
        {
            return false;
        }

        rest = rest[(name + 2)..].TrimStart();
        return true;
    }

    private static string? Matcher(ReadOnlySpan<char> rest)
    {
        var close = rest.IndexOf(')');
        if (close < 0)
        {
            return null;
        }

        rest = rest[(close + 1)..];
        var negated = false;
        while (true)
        {
            if (rest.StartsWith(".not."))
            {
                negated = true;
                rest = rest[4..];
            }
            else if (rest.StartsWith(".resolves.") || rest.StartsWith(".rejects."))
            {
                rest = rest[(rest[1..].IndexOf('.') + 1)..];
            }
            else
            {
                break;
            }
        }

        if (!rest.StartsWith("."))
        {
            return null;
        }

        rest = rest[1..];
        var name = Letters(rest);
        if (name == 0 || !rest[name..].StartsWith("("))
        {
            return null;
        }

        return negated ? string.Concat("not ", rest[..name]) : rest[..name].ToString();
    }

    private static string? Call(ReadOnlySpan<char> rest)
    {
        var target = Letters(rest);
        if (target == 0 || !rest[target..].StartsWith("."))
        {
            return null;
        }

        var method = Letters(rest[(target + 1)..]);
        var end = target + 1 + method;
        return method > 0 && rest[end..].StartsWith(":") ? rest[..end].ToString() : null;
    }

    private static int Letters(ReadOnlySpan<char> text)
    {
        var count = 0;
        while (count < text.Length && char.IsAsciiLetter(text[count]))
        {
            count++;
        }

        return count;
    }

    private static string CollapseSpaces(string line)
    {
        var output = new StringBuilder(line.Length);
        var space = false;
        foreach (var c in line)
        {
            if (char.IsWhiteSpace(c))
            {
                space = output.Length > 0;
                continue;
            }

            if (space)
            {
                output.Append(' ');
                space = false;
            }

            output.Append(c);
        }

        return output.ToString();
    }
}
