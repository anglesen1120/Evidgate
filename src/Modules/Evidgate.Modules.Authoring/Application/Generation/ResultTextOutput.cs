using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Healing.Contracts;

namespace Evidgate.Modules.Authoring.Application.Generation;

/// <summary>One cited statement of a result text, in the form the server stores.</summary>
/// <param name="Text">The statement in NFC.</param>
/// <param name="Citations">The fact numbers it rests on, from 1, in the order sent.</param>
/// <param name="Hypothesis">A triage observation's suggested kind of cause, or null for a summary.</param>
/// <param name="NextCheck">What a developer could look at next, or null for a summary.</param>
internal sealed record ResultTextStatement(
    string Text,
    IReadOnlyList<int> Citations,
    string? Hypothesis,
    string? NextCheck);

/// <summary>
/// Parses the only output a release summary or failure triage accepts from a model. The schema keeps the shape
/// closed; the checks below keep the content tied to the facts that were sent: a statement names facts that
/// exist, and every number it writes in digits occurs in one of the facts it names. No statement carries a URL or a
/// control or format character: the facts hold neither, and the text is shown without a human review.
/// </summary>
internal static partial class ResultTextOutput
{
    private const int NumberTimeoutMilliseconds = 200;

    /// <summary>
    /// Validates the answer against its schema, then refuses it when a citation is missing or names no sent fact, or
    /// when a number is not backed by a cited fact. Never throws on model output and never echoes it.
    /// </summary>
    /// <param name="schemas">The compiled contract schemas.</param>
    /// <param name="schemaKey">The schema the answer was asked under.</param>
    /// <param name="content">The raw model output.</param>
    /// <param name="facts">The numbered fact records that were sent, record i being fact i.</param>
    /// <returns>The statements, or null when the answer is refused.</returns>
    internal static IReadOnlyList<ResultTextStatement>? Parse(
        ContractSchemaSet schemas,
        string schemaKey,
        string? content,
        IReadOnlyList<AuthoringLlmInput>? facts)
    {
        ArgumentNullException.ThrowIfNull(schemas);

        if (string.IsNullOrWhiteSpace(content) || facts is null || facts.Count == 0 || !schemas.Contains(schemaKey)
            || !schemas.Validate(schemaKey, Encoding.UTF8.GetBytes(content)).IsValid)
        {
            return null;
        }

        var statements = Read(content);
        return statements is not null && CitationsAreKnown(statements, facts.Count) && NumbersAreCited(statements, facts)
            ? statements
            : null;
    }

    /// <summary>True when every statement cites at least one fact and every citation names a fact that was sent.</summary>
    /// <param name="statements">The statements.</param>
    /// <param name="factCount">How many facts were sent.</param>
    internal static bool CitationsAreKnown(IReadOnlyList<ResultTextStatement> statements, int factCount) =>
        statements.All(statement => statement.Citations.Count > 0
            && statement.Citations.All(number => number >= 1 && number <= factCount));

    /// <summary>
    /// True when no statement writes a numeric character outside 0-9 and every number it writes occurs, as a whole
    /// token, in a value of one fact it cites. Neither the <c>fact:n</c> label nor a member name, which holds the
    /// position of a list item, counts.
    /// </summary>
    /// <param name="statements">The statements, whose citations are already known to name a fact.</param>
    /// <param name="facts">The numbered fact records.</param>
    internal static bool NumbersAreCited(
        IReadOnlyList<ResultTextStatement> statements,
        IReadOnlyList<AuthoringLlmInput> facts)
    {
        try
        {
            foreach (var statement in statements)
            {
                var written = new[] { statement.Text, statement.NextCheck };
                if (written.Any(HasForeignDigit))
                {
                    return false;
                }

                var cited = statement.Citations
                    .SelectMany(number => facts[number - 1].Text.Split('\n'))
                    .SelectMany(line => NumberTokens().Matches(Value(line)).Select(match => match.Value))
                    .ToHashSet(StringComparer.Ordinal);
                if (written.Any(field => field is not null
                        && NumberTokens().Matches(field).Any(match => !cited.Contains(match.Value))))
                {
                    return false;
                }
            }

            return true;
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    // A record is one `member: value` line per member.
    private static string Value(string line)
    {
        var at = line.IndexOf(": ", StringComparison.Ordinal);
        return at < 0 ? line : line[(at + 2)..];
    }

    // A digit of another script, a superscript or a numeral sign would pass for a number and escape the token match.
    private static bool HasForeignDigit(string? text) =>
        text is not null && text.EnumerateRunes().Any(rune => !rune.IsAscii && Rune.IsNumber(rune));

    private static bool IsShowable(string text) =>
        RoleProfileText.IsClean(text, allowLineBreaks: true) && !ResultFactText.HasUrl(text);

    // The schema has bounded the array, typed every member and made the citations unique.
    private static List<ResultTextStatement>? Read(string content)
    {
        try
        {
            using var document = JsonDocument.Parse(content);
            if (!document.RootElement.TryGetProperty("statements", out var items) || items.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var statements = new List<ResultTextStatement>(items.GetArrayLength());
            foreach (var item in items.EnumerateArray())
            {
                var text = AuthoringText.Normalize(item.GetProperty("text").GetString());
                var nextCheck = item.TryGetProperty("next_check", out var check)
                    ? AuthoringText.Normalize(check.GetString())
                    : null;
                if (string.IsNullOrWhiteSpace(text) || (nextCheck is not null && string.IsNullOrWhiteSpace(nextCheck))
                    || !IsShowable(text) || (nextCheck is not null && !IsShowable(nextCheck)))
                {
                    return null;
                }

                statements.Add(new ResultTextStatement(
                    text,
                    [.. item.GetProperty("citations").EnumerateArray().Select(number => number.GetInt32())],
                    item.TryGetProperty("hypothesis", out var hypothesis) ? hypothesis.GetString() : null,
                    nextCheck));
            }

            return statements;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    // Digits with the separators that can sit inside one number: 1,000 and 3.5 are one token each.
    [GeneratedRegex(@"[0-9]+(?:[.,][0-9]+)*", RegexOptions.CultureInvariant, NumberTimeoutMilliseconds)]
    private static partial Regex NumberTokens();
}
