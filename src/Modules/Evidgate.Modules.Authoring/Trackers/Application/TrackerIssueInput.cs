using System.Text.Json;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application;

namespace Evidgate.Modules.Authoring.Trackers.Application;

/// <summary>The parsed body of a preview or a create.</summary>
internal sealed record TrackerIssueInput(Guid ConnectionId, TrackerIssueSource Source, string ContentHash)
{
    private const int MaxExecutionKey = 1024;
    private const int MaxContentHash = 128;

    internal static readonly string[] PreviewMembers = ["connection_id", "source"];

    internal static readonly string[] CreateMembers = ["connection_id", "source", "content_hash"];

    private static readonly string[] SourceMembers = ["manual_result_id", "run_id", "execution_key", "attempt_no"];

    /// <summary>A preview carries no hash; its value is then empty.</summary>
    internal static Result<TrackerIssueInput> Parse(JsonElement body, bool withHash)
    {
        if (Id(body, "connection_id") is not { } connectionId)
        {
            return Invalid("/connection_id", "connection_id must be a UUID");
        }

        if (!body.TryGetProperty("source", out var source) || source.ValueKind != JsonValueKind.Object
            || source.EnumerateObject().Any(member => !SourceMembers.Contains(member.Name, StringComparer.Ordinal))
            || ParseSource(source) is not { } parsed)
        {
            return Invalid("/source", "source is manual_result_id alone, or run_id, execution_key and attempt_no");
        }

        var hash = string.Empty;
        if (withHash)
        {
            hash = Text(body, "content_hash", MaxContentHash) ?? string.Empty;
            if (hash.Length == 0)
            {
                return Invalid("/content_hash", "content_hash is the value the preview answered");
            }
        }

        return Result.Success(new TrackerIssueInput(connectionId, parsed, hash));
    }

    private static TrackerIssueSource? ParseSource(JsonElement source)
    {
        var members = source.EnumerateObject().Count(member => member.Value.ValueKind != JsonValueKind.Null);
        if (Id(source, "manual_result_id") is { } result)
        {
            return members == 1 ? new TrackerIssueSource(result, Guid.Empty, null, 0) : null;
        }

        return members == 3
            && Id(source, "run_id") is { } run
            && Text(source, "execution_key", MaxExecutionKey) is { Length: > 0 } key
            && source.TryGetProperty("attempt_no", out var number)
            && number.ValueKind == JsonValueKind.Number
            && number.TryGetInt32(out var attempt)
            && attempt > 0
                ? new TrackerIssueSource(Guid.Empty, run, key, attempt)
                : null;
    }

    private static Guid? Id(JsonElement node, string name) =>
        Text(node, name, maxLength: 36) is { } text && Guid.TryParse(text, out var id) && id != Guid.Empty ? id : null;

    // A lone surrogate or a NUL cannot be stored or compared; either reads as an absent member.
    private static string? Text(JsonElement node, string name, int maxLength)
    {
        if (!node.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        try
        {
            var text = value.GetString()!;
            return text.Length <= maxLength && !text.Contains('\0', StringComparison.Ordinal) ? text : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static Result<TrackerIssueInput> Invalid(string path, string message) =>
        Result.Failure<TrackerIssueInput>(AuthoringErrors.Invalid(path, "invalid_value", message));
}
