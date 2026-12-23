using System.Globalization;
using System.Text.Json.Nodes;
using Evidgate.BuildingBlocks.Canonicalization;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Trackers.Infrastructure;

using Evidgate.BuildingBlocks.SharedKernel.Security;

namespace Evidgate.Modules.Authoring.Trackers.Application;

/// <summary>
/// The last shaping of an issue before it is stored. The sources already clean their text; this repeats the caps the
/// columns enforce, so one out-of-range value from a source can never fail a whole page, and it names the hash that
/// tells a changed issue from an unchanged one.
/// </summary>
internal static class TrackerIssueShape
{
    /// <summary>The most acceptance criteria one story keeps.</summary>
    internal const int MaxAcceptanceCriteria = 50;

    private const int MaxProviderIdCodePoints = 200;
    private const int MaxKeyCodePoints = 128;
    private const int MaxUrlLength = 2048;
    private const int MaxAcceptanceCodePoints = 2_000;

    /// <summary>The issue with every field inside its column bound, or null when it has no usable identity.</summary>
    /// <param name="issue">The issue as a source produced it.</param>
    internal static ImportedIssue? Clean(ImportedIssue issue)
    {
        ArgumentNullException.ThrowIfNull(issue);

        var key = TrackerImportText.Normalize(issue.Key, MaxKeyCodePoints);
        var providerId = TrackerImportText.Normalize(issue.ProviderId, MaxProviderIdCodePoints);
        if (key.Length == 0 || providerId.Length == 0 || providerId != issue.ProviderId)
        {
            return null;
        }

        var title = TrackerImportText.Normalize(issue.Title, RequirementRules.MaximumTitleCodePoints);
        var criteria = (issue.AcceptanceCriteria ?? [])
            .Select(text => TrackerImportText.Normalize(text, MaxAcceptanceCodePoints))
            .Where(text => text.Length > 0)
            .Take(MaxAcceptanceCriteria)
            .ToArray();
        var parent = issue.ParentProviderId is { Length: > 0 } rawParent && rawParent.Length <= MaxProviderIdCodePoints
            ? rawParent
            : null;

        return issue with
        {
            ProviderId = providerId,
            Key = key,
            Title = title.Length == 0 ? key : title,
            Body = TrackerImportText.Normalize(issue.Body, RequirementRules.MaximumBodyCodePoints),
            Url = DisplayUrl(issue.Url),
            ParentProviderId = parent,
            AcceptanceCriteria = criteria,
        };
    }

    /// <summary>The title as stored on the tracker item cache, or null when it looks like a secret.</summary>
    /// <param name="title">The cleaned issue title.</param>
    internal static string? StoredTitle(string title) =>
        SecretShape.ProseLooksSecret(title) ? null : title;

    /// <summary>The <c>sha256:</c> hash of everything an import writes about the issue, so equal hashes mean nothing to rewrite.</summary>
    /// <param name="issue">A cleaned issue.</param>
    internal static string Hash(ImportedIssue issue)
    {
        ArgumentNullException.ThrowIfNull(issue);

        var criteria = new JsonArray();
        foreach (var text in issue.AcceptanceCriteria)
        {
            criteria.Add(JsonValue.Create(text));
        }

        var document = new JsonObject
        {
            ["key"] = issue.Key,
            ["kind"] = KindCode(issue.Kind),
            ["title"] = issue.Title,
            ["body"] = issue.Body,
            ["parent"] = issue.ParentProviderId,
            ["acceptance"] = criteria,
        };

        return CanonicalHash.Compute(document.ToJsonString());
    }

    /// <summary>The stored <c>tracker_item.kind</c> text.</summary>
    /// <param name="kind">The mapped kind.</param>
    internal static string KindCode(TrackerItemKind kind) => kind switch
    {
        TrackerItemKind.Story => "story",
        TrackerItemKind.Epic => "epic",
        TrackerItemKind.Bug => "bug",
        _ => "other",
    };

    /// <summary>The reference label of the n-th acceptance criterion of an issue, or null when it would not fit the label rule.</summary>
    /// <param name="key">The issue key.</param>
    /// <param name="number">The 1-based position.</param>
    internal static string? AcceptanceRef(string key, int number)
    {
        var label = string.Create(CultureInfo.InvariantCulture, $"{key}#AC{number}");

        return RequirementRules.IsExternalRef(label) ? label : null;
    }

    /// <summary>The 1-based position a criterion label carries (<c>KEY#AC3</c> gives 3), or null when it carries none.</summary>
    /// <remarks>Reimports match children by position, so a renamed issue key still finds its criteria.</remarks>
    /// <param name="externalRef">The stored label.</param>
    internal static int? AcceptanceOrdinal(string? externalRef)
    {
        if (externalRef is null)
        {
            return null;
        }

        var marker = externalRef.LastIndexOf("#AC", StringComparison.Ordinal);
        if (marker < 0 || !int.TryParse(externalRef.AsSpan(marker + 3), NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number < 1)
        {
            return null;
        }

        return number;
    }

    /// <summary>The title of an acceptance criterion: its first line cut to the title bound, or the whole text when it is a single line.</summary>
    /// <param name="text">The criterion text.</param>
    internal static string AcceptanceTitle(string text)
    {
        var firstLine = text.Split('\n', 2)[0].Trim();

        return TrackerImportText.Normalize(firstLine.Length == 0 ? text : firstLine, RequirementRules.MaximumTitleCodePoints);
    }

    /// <summary>The first <paramref name="maxCodePoints"/> code points of <paramref name="text"/>, never cutting a surrogate pair.</summary>
    /// <param name="text">A cleaned text.</param>
    /// <param name="maxCodePoints">The bound.</param>
    internal static string Excerpt(string text, int maxCodePoints)
    {
        var end = 0;
        for (var count = 0; count < maxCodePoints && end < text.Length; count++)
        {
            end += char.IsHighSurrogate(text[end]) && end + 1 < text.Length ? 2 : 1;
        }

        return text[..end];
    }

    // Display only and never fetched: an https link without whitespace or control characters, or nothing.
    private static string? DisplayUrl(string? url)
    {
        if (string.IsNullOrEmpty(url)
            || url.Length > MaxUrlLength
            || !url.StartsWith("https://", StringComparison.Ordinal)
            || url.Any(char.IsControl)
            || url.Any(char.IsWhiteSpace))
        {
            return null;
        }

        return url;
    }
}
