using System.Text.Json;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.BuildingBlocks.SharedKernel.Serialization;
using Evidgate.Modules.Orchestrator.Application.Releases;

namespace Evidgate.Modules.Orchestrator.Application.Jobs;

/// <summary>A parsed heartbeat body.</summary>
/// <param name="LeaseId">The lease the agent says it holds.</param>
/// <param name="Epoch">The epoch of that lease.</param>
/// <param name="Status"><c>running</c>, <c>finished</c> or null.</param>
/// <param name="Reason">One of <see cref="JobRules.FinishReasons"/>, only with <c>finished</c>; otherwise null.</param>
internal sealed record JobHeartbeat(Guid LeaseId, int Epoch, string? Status, string? Reason);

/// <summary>
/// The closed body of the heartbeat route. Bytes that are not JSON are 400; a member the route does not accept, a
/// missing one or one out of bounds is 422 <c>request_invalid</c>.
/// </summary>
internal static class JobHeartbeatBody
{
    private static readonly string[] Allowed = ["lease_id", "epoch", "status", "reason"];

    internal static (JobHeartbeat? Beat, Error? Error) Read(ReadOnlyMemory<byte> content)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(content);
        }
        catch (JsonException)
        {
            return (null, Error.BadRequest("the body is not valid JSON", [new ErrorDetail(string.Empty, "invalid_json")]));
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, Invalid("$", "invalid_type"));
            }

            return ReleaseBody.Members(root, Allowed, null) is { } closed ? (null, closed) : ReadMembers(root);
        }
    }

    private static (JobHeartbeat? Beat, Error? Error) ReadMembers(JsonElement root)
    {
        if (!root.TryGetProperty("lease_id", out var leaseElement)
            || Text(leaseElement) is not { } leaseText
            || !Guid.TryParseExact(leaseText, "D", out var leaseId))
        {
            return (null, Invalid("/lease_id", "invalid_value"));
        }

        if (!root.TryGetProperty("epoch", out var epochElement)
            || epochElement.ValueKind != JsonValueKind.Number
            || !epochElement.TryGetInt32(out var epoch)
            || epoch < 1)
        {
            return (null, Invalid("/epoch", "invalid_value"));
        }

        string? status = null;
        if (root.TryGetProperty("status", out var statusElement))
        {
            status = Text(statusElement);
            if (status is not (JobRules.Running or JobRules.Finished))
            {
                return (null, Invalid("/status", "invalid_value"));
            }
        }

        string? reason = null;
        if (root.TryGetProperty("reason", out var reasonElement))
        {
            reason = Text(reasonElement);
            if (reason is null || status != JobRules.Finished || !JobRules.FinishReasons.Contains(reason))
            {
                return (null, Invalid("/reason", "invalid_value"));
            }
        }

        return (new JobHeartbeat(leaseId, epoch, status, reason), null);
    }

    private static string? Text(JsonElement element) =>
        element.ValueKind == JsonValueKind.String && !UnstorableJsonText.HasUnstorableText(element)
            ? element.GetString()
            : null;

    private static Error Invalid(string path, string reason) =>
        Error.Invalid("the heartbeat body is not valid", [new ErrorDetail(path, reason)]);
}
