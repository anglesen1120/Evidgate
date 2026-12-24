using System.Globalization;
using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.Observability.Redaction;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.BuildingBlocks.SharedKernel.Security;
using Evidgate.Modules.Authoring.Domain;

namespace Evidgate.Modules.Authoring.Trackers.Application;

/// <summary>
/// The one builder of what leaves Evidgate for a tracker: every text is cleaned, redacted, refused when it still looks
/// like a secret, and bounded. The preview and the create run it over the same facts, so the hashes agree.
/// </summary>
internal sealed class TrackerIssueContent(SecretRedactor redactor)
{
    private const int MaxTitle = 200;
    private const int MaxSteps = 25;
    private const int MaxStepText = 400;
    private const int MaxActual = 2000;
    private const int MaxName = 200;

    // The window the redaction patterns are given; wider than any stored field, and wider than every cap above.
    private const int RedactionWindow = 8 * 1024;

    internal Result<TrackerIssueDraft> Compose(
        ITrackerIssueWriter writer, TrackerIssueTarget target, TrackerIssueFacts facts)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(facts);

        var refused = false;
        string Safe(string? raw, int max) => Field(raw, max, ref refused);

        var title = Safe(facts.Title, MaxTitle).ReplaceLineEndings(" ");
        var actions = new List<string>();
        var expected = new List<string>();
        for (var i = 0; i < Math.Min(facts.Steps.Count, MaxSteps); i++)
        {
            var number = (i + 1).ToString(CultureInfo.InvariantCulture);
            Add(actions, Safe(facts.Steps[i].Action, MaxStepText), number);
            Add(expected, Safe(facts.Steps[i].Expected, MaxStepText), number);
        }

        if (facts.Steps.Count > MaxSteps)
        {
            actions.Add("(further steps are in Evidgate)");
        }

        var blocks = new List<TrackerTextBlock>(6);
        Block(blocks, "Steps", actions);
        Block(blocks, "Expected", expected);
        if (facts.Steps.Count > 0)
        {
            blocks.Add(new TrackerTextBlock("Test data", ["Left out of this issue; it stays in Evidgate."]));
        }

        Block(blocks, "Actual", Lines(Safe(facts.Actual, MaxActual)));
        Block(blocks, "Environment", Lines(Safe(facts.Environment, MaxName)));
        Block(blocks, "Build", Lines(Safe(facts.Build, MaxName)));

        if (refused)
        {
            return Result.Failure<TrackerIssueDraft>(Error.Unprocessable(
                ApiErrorCode.TrackerContentRefused,
                "a text of this result looks like it holds a secret, so nothing can be sent to the tracker"));
        }

        if (title.Length == 0)
        {
            title = "Failed test";
        }

        var description = writer.Describe(blocks);
        var hash = RequirementRules.ContentHash(JsonSerializer.Serialize(new[]
        {
            TrackerProviders.ToWire(writer.Provider), target.ResourceId, target.ProjectKey, title, description,
            facts.EvidenceUrl.AbsoluteUri,
        }));
        return Result.Success(new TrackerIssueDraft(title, description, facts.EvidenceUrl, hash));
    }

    private string Field(string? raw, int max, ref bool refused)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return string.Empty;
        }

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var redacted = redactor.RedactTextCounted(Clean(raw), counts, RedactionWindow);
        if (counts.ContainsKey("regex_timeout") || SecretShape.ProseLooksSecret(redacted))
        {
            refused = true;
            return string.Empty;
        }

        return Cap(redacted, max);
    }

    // Line breaks survive; other control and invisible format characters do not, and a lone surrogate is replaced.
    private static string Clean(string text)
    {
        var builder = new StringBuilder(text.Length);
        Span<char> units = stackalloc char[2];
        foreach (var rune in text.ReplaceLineEndings("\n").EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (rune.Value != '\n' && category is UnicodeCategory.Control or UnicodeCategory.Format)
            {
                builder.Append(' ');
                continue;
            }

            builder.Append(units[..rune.EncodeToUtf16(units)]);
        }

        return builder.ToString().Normalize(NormalizationForm.FormC).Trim();
    }

    // The ellipsis counts towards the bound: the stored item and the provider both cap the title.
    private static string Cap(string text, int max)
    {
        var count = 0;
        var index = 0;
        var cut = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (++count > max)
            {
                return text[..cut].TrimEnd() + "…";
            }

            if (count < max)
            {
                cut = index + rune.Utf16SequenceLength;
            }

            index += rune.Utf16SequenceLength;
        }

        return text;
    }

    private static void Add(List<string> lines, string text, string number)
    {
        if (text.Length > 0)
        {
            lines.Add($"{number}. {text.ReplaceLineEndings(" ")}");
        }
    }

    private static List<string> Lines(string text) =>
        [.. text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    private static void Block(List<TrackerTextBlock> blocks, string heading, List<string> lines)
    {
        if (lines.Count > 0)
        {
            blocks.Add(new TrackerTextBlock(heading, lines));
        }
    }
}
