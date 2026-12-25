using System.Text.RegularExpressions;

namespace Architecture.Tests.Rules;

/// <summary>
/// A catalogue case has a server id and the id written in the customer's file. A seed that gives both the same value
/// lets a reader that takes the wrong one pass every test, so each statement inserting a case must give them apart.
/// The rule reads C# source text: the column list, the value expressions and, for parameters, the values bound to them.
/// </summary>
public static partial class TestCaseSeedRules
{
    /// <summary>How many statements were found, and what is wrong with those that fail.</summary>
    public sealed record Findings(int Statements, IReadOnlyList<string> Violations);

    public static Findings Scan(IEnumerable<(string Path, string Text)> files)
    {
        var statements = 0;
        var violations = new List<string>();
        foreach (var (path, text) in files)
        {
            var source = Concatenation().Replace(text, string.Empty);
            foreach (Match insert in Insert().Matches(source))
            {
                statements++;
                if (Check(source, insert) is { } reason)
                {
                    violations.Add($"{path}: {reason}");
                }
            }
        }

        return new Findings(statements, violations);
    }

    private static string? Check(string source, Match insert)
    {
        var columns = insert.Groups["columns"].Value.Split(',', StringSplitOptions.TrimEntries);
        var id = Array.IndexOf(columns, "id");
        var annotation = Array.IndexOf(columns, "annotation_id");
        var rows = Rows(source, insert);
        if (id < 0 || annotation < 0 || rows.Count == 0 || rows.Any(row => row?.Count != columns.Length))
        {
            return "cannot read the id and annotation_id of this insert";
        }

        return rows.Select(row => Compare(source, insert.Index, row![id], row[annotation]))
            .FirstOrDefault(reason => reason is not null);
    }

    /// <summary>The value expressions of each row: <c>values</c> tuples, or the list of an <c>insert … select</c>.</summary>
    private static List<List<string>?> Rows(string source, Match insert)
    {
        var rows = new List<List<string>?>();
        var head = RowsHead().Match(source, insert.Index + insert.Length);
        if (!head.Success)
        {
            return rows;
        }

        var next = head.Index + head.Length;
        if (head.Groups["select"].Success)
        {
            rows.Add(Expressions(source, next, out _));
            return rows;
        }

        // Rows joined in from a variable are written just above the statement, as one interpolated tuple.
        if (next >= source.Length || source[next] != '(')
        {
            var template = source.LastIndexOf("$\"(", insert.Index, StringComparison.Ordinal);
            if (template >= 0)
            {
                rows.Add(Expressions(source, template + 3, out _));
            }

            return rows;
        }

        while (next < source.Length && source[next] == '(')
        {
            rows.Add(Expressions(source, next + 1, out var end));
            var separator = TupleSeparator().Match(source, end);
            next = separator.Success ? separator.Index + separator.Length : source.Length;
        }

        return rows;
    }

    private static string? Compare(string source, int statement, string id, string annotation)
    {
        var (left, right) = (Unformatted(id), Unformatted(annotation));
        if (left.StartsWith('@') && right.StartsWith('@'))
        {
            if (left == right)
            {
                return $"id and annotation_id are the one parameter {left}";
            }

            var boundId = Bound(source, statement, left[1..]);
            var boundAnnotation = Bound(source, statement, right[1..]);
            if (boundId is null || boundAnnotation is null)
            {
                return $"cannot find the values bound to {left} and {right}";
            }

            (left, right) = (boundId, boundAnnotation);
        }

        // Two calls of a generator are spelled alike and answer two values.
        return left == right && !Generator().IsMatch(left) ? $"id and annotation_id are both {left}" : null;
    }

    /// <summary>The first <c>("name", value)</c> after the statement, a parameter tuple and AddWithValue alike.</summary>
    private static string? Bound(string source, int statement, string name)
    {
        var opening = $"(\"{name}\",";
        var binding = source.IndexOf(opening, statement, StringComparison.Ordinal);
        if (binding < 0)
        {
            return null;
        }

        return Expressions(source, binding + opening.Length, out _) is [var value, ..] ? Unformatted(value) : null;
    }

    /// <summary>
    /// The comma-separated expressions from <paramref name="start"/> up to the closing bracket, or the word
    /// <c>from</c>, that no bracket or SQL quote encloses; null when the text ends first.
    /// </summary>
    private static List<string>? Expressions(string source, int start, out int end)
    {
        var expressions = new List<string>();
        var (depth, quoted, last) = (0, false, start);
        for (var i = start; i < source.Length; i++)
        {
            var c = source[i];
            if (c == '\'')
            {
                quoted = !quoted;
            }
            else if (!quoted && c is '(' or '{' or '[')
            {
                depth++;
            }
            else if (!quoted && depth > 0 && c is ')' or '}' or ']')
            {
                depth--;
            }
            else if (!quoted && depth == 0 && (c is ',' or ')' || From().IsMatch(source.AsSpan(i - 1, Math.Min(6, source.Length - i + 1)))))
            {
                expressions.Add(source[last..i].Trim());
                if (c != ',')
                {
                    end = i + 1;
                    return expressions;
                }

                last = i + 1;
            }
        }

        end = source.Length;
        return null;
    }

    private static string Unformatted(string expression) => GuidFormat().Replace(expression, string.Empty);

    [GeneratedRegex(@"""\s*\+\s*\$*""")]
    private static partial Regex Concatenation();

    [GeneratedRegex(@"insert\s+into\s+public\.test_case\s*\((?<columns>[^)]*)\)", RegexOptions.IgnoreCase)]
    private static partial Regex Insert();

    [GeneratedRegex(@"\G\s*(?:values|(?<select>select))\s*", RegexOptions.IgnoreCase)]
    private static partial Regex RowsHead();

    [GeneratedRegex(@"\G\s*,\s*")]
    private static partial Regex TupleSeparator();

    [GeneratedRegex(@"^\sfrom\s", RegexOptions.IgnoreCase)]
    private static partial Regex From();

    [GeneratedRegex(@":[DNBP](?=\})")]
    private static partial Regex GuidFormat();

    [GeneratedRegex(@"^'?\{*(uuidv7|gen_random_uuid|Guid\.CreateVersion7|Guid\.NewGuid)\(\)\}*'?$", RegexOptions.IgnoreCase)]
    private static partial Regex Generator();
}
