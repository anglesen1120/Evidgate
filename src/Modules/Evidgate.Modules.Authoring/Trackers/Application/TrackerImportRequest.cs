using System.Text.Json;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application;

namespace Evidgate.Modules.Authoring.Trackers.Application;

/// <summary>A parsed import body: the filter and the cursor of the page to resume from.</summary>
/// <param name="Filter">What to read.</param>
/// <param name="Cursor">The provider cursor, or null for the first page.</param>
internal sealed record TrackerImportRequest(TrackerImportFilter Filter, string? Cursor)
{
    /// <summary>The members an import body may carry.</summary>
    internal static readonly string[] Members =
        ["resource_id", "query", "project_ref", "epic_ref", "cycle_ref", "bug_label", "acceptance_field", "cursor"];

    private const int MaxValueLength = 200;
    private const int MaxCursorLength = TrackerImportCursor.MaxLength;

    /// <summary>
    /// Reads the body members: strings only, trimmed, bounded, without control characters. They are passed on as data
    /// to the provider's own query language by the source and never joined into query text here.
    /// </summary>
    /// <param name="body">The parsed JSON object whose root members were already checked.</param>
    internal static Result<TrackerImportRequest> Parse(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object)
        {
            return Result.Failure<TrackerImportRequest>(AuthoringErrors.Invalid(string.Empty, "invalid_type", "the body must be a JSON object"));
        }

        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var name in Members)
        {
            var read = Read(body, name, name == "cursor" ? MaxCursorLength : MaxValueLength);
            if (!read.IsSuccess)
            {
                return Result.Failure<TrackerImportRequest>(read.Error!);
            }

            values[name] = read.Value;
        }

        if (values["resource_id"] is null)
        {
            return Result.Failure<TrackerImportRequest>(AuthoringErrors.Invalid("/resource_id", "required", "resource_id is required"));
        }

        return Result.Success(new TrackerImportRequest(
            new TrackerImportFilter(
                values["resource_id"]!,
                values["query"],
                values["project_ref"],
                values["epic_ref"],
                values["cycle_ref"],
                values["bug_label"],
                values["acceptance_field"]),
            values["cursor"]));
    }

    private static Result<string?> Read(JsonElement body, string name, int maxLength)
    {
        if (!body.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return Result.Success<string?>(null);
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            return Result.Failure<string?>(AuthoringErrors.Invalid("/" + name, "invalid_type", name + " must be a string"));
        }

        var text = element.GetString()!.Trim();
        if (text.Length == 0)
        {
            return Result.Success<string?>(null);
        }

        if (text.Length > maxLength || text.Any(char.IsControl))
        {
            return Result.Failure<string?>(AuthoringErrors.Invalid("/" + name, "invalid_value", name + " is too long or holds a control character"));
        }

        return Result.Success<string?>(text);
    }
}
