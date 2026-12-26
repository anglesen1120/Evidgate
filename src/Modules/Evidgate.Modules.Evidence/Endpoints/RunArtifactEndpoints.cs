using System.Globalization;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Evidence.Application;
using Evidgate.Modules.Evidence.Application.Artifacts;
using Mediator;
using Microsoft.AspNetCore.Http;

namespace Evidgate.Modules.Evidence.Endpoints;

/// <summary>The binding of the run's file list.</summary>
internal static class RunArtifactEndpoints
{
    /// <summary>
    /// <c>GET /v1/runs/{r}/artifacts</c>. <c>limit</c> and <c>cursor</c> bind as on the run's report list;
    /// <c>execution_key</c> and <c>attempt_no</c> are single values that come together. The answer is per-caller, so
    /// no cache may store it.
    /// </summary>
    internal static async Task<Result<RunArtifactPage>> ListRunArtifactsAsync(
        Guid r,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = EvidenceEndpoints.NoStore;

        var query = context.Request.Query;
        if (ReportReadEndpoints.PageLimitError(query["limit"], out var limit) is { } limitError)
        {
            return Result.Failure<RunArtifactPage>(limitError);
        }

        if (AttemptError(query, out var attempt) is { } attemptError)
        {
            return Result.Failure<RunArtifactPage>(attemptError);
        }

        string? cursor = query["cursor"];

        return await mediator.Send(
            new ListRunArtifacts(r, attempt, string.IsNullOrEmpty(cursor) ? null : cursor, limit),
            cancellationToken).ConfigureAwait(false);
    }

    private static Error? AttemptError(IQueryCollection query, out (string ExecutionKey, int AttemptNo)? attempt)
    {
        attempt = null;
        var hasKey = query.TryGetValue("execution_key", out var keys);
        var hasNumber = query.TryGetValue("attempt_no", out var numbers);

        if (!hasKey && !hasNumber)
        {
            return null;
        }

        if (!hasKey || !hasNumber)
        {
            return Invalid(hasKey ? "attempt_no" : "execution_key", "required");
        }

        // A repeated value would otherwise silently narrow the page to whichever occurrence came first.
        if (keys.Count != 1 || keys[0] is not { } key || !ArtifactShape.IsExecutionKey(key))
        {
            return Invalid("execution_key", "invalid_value");
        }

        if (numbers.Count != 1
            || !int.TryParse(numbers[0], NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            || number < 1)
        {
            return Invalid("attempt_no", "invalid_value");
        }

        attempt = (key, number);

        return null;
    }

    private static Error Invalid(string name, string code) =>
        Error.Invalid($"{name} has an invalid value", [new ErrorDetail(name, code)]);
}
