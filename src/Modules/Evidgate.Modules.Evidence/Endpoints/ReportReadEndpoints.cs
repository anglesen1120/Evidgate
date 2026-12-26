using System.Globalization;
using System.Numerics;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Evidence.Application;
using Mediator;
using Microsoft.AspNetCore.Http;

namespace Evidgate.Modules.Evidence.Endpoints;

/// <summary>
/// The reads of a run's stored reports: the list and the comparison, with the page-size binding every run list here
/// shares. Kept in their own file so the artifact endpoints stay inside the module's file-size bound.
/// </summary>
internal static class ReportReadEndpoints
{
    /// <summary>Default page size of the report comparison (00 §9.1, as every other cursor list).</summary>
    private const int DefaultLimit = 50;

    /// <summary>Largest accepted page size of the report comparison (00 §9.1).</summary>
    private const int MaxLimit = 200;

    /// <summary>
    /// <c>GET /v1/runs/{r}/reports/{report_id}/comparison</c>: one stored report against the events its parse wrote.
    /// The pipeline authorizes <c>run:read</c>; the <c>limit</c>/<c>cursor</c> binding is the cursor-list convention
    /// of 00 §9.1, and the answer is per-caller, so no cache may store it.
    /// </summary>
    /// <param name="r">The run the report must belong to.</param>
    /// <param name="report_id">The stored report the path names.</param>
    /// <param name="context">The request, for the query string and the response headers.</param>
    /// <param name="mediator">Dispatches the read.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    internal static async Task<Result<ReportComparison>> GetReportComparisonAsync(
        Guid r,
        Guid report_id,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = EvidenceEndpoints.NoStore;

        if (PageLimitError(context.Request.Query["limit"], out var limit) is { } error)
        {
            return Result.Failure<ReportComparison>(error);
        }

        return await mediator.Send(
            new Application.Reports.GetReportComparison(r, report_id, Blank(context.Request.Query["cursor"]), limit),
            cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<Result<RunReportPage>> ListRunReportsAsync(
        Guid r,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = EvidenceEndpoints.NoStore;

        if (PageLimitError(context.Request.Query["limit"], out var limit) is { } error)
        {
            return Result.Failure<RunReportPage>(error);
        }

        return await mediator.Send(
            new Application.Reports.ListRunReports(r, Blank(context.Request.Query["cursor"]), limit),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// A run list's page size: absent or blank keeps the default. A value that is not the canonical decimal
    /// spelling of an integer is the route's 400 (malformed), while a canonical integer outside 1–200 — a negative
    /// one included — is the list 422 with <c>details[].path</c> = <c>limit</c>, exactly as the evidence-revision
    /// list binds the same member.
    /// </summary>
    /// <param name="raw">The raw query value.</param>
    /// <param name="limit">The page size the query uses.</param>
    internal static Error? PageLimitError(string? raw, out int limit)
    {
        limit = DefaultLimit;

        if (string.IsNullOrEmpty(raw))
        {
            return null;
        }

        // A sign is allowed so that `-1` reads as the integer it is and takes the range answer below, not the
        // malformed one; the canonical spelling check then refuses `+5` and `01`, whose value alone would pass.
        if (!BigInteger.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed)
            || !string.Equals(parsed.ToString(CultureInfo.InvariantCulture), raw, StringComparison.Ordinal))
        {
            return Error.BadRequest(
                "limit must be a canonical integer (00 §9.1); the request is malformed",
                [new ErrorDetail("limit", "malformed")]);
        }

        // Read unbounded so a canonical integer of any size is a range error, not a malformed one.
        if (parsed < 1 || parsed > MaxLimit)
        {
            return Error.Invalid(
                string.Create(CultureInfo.InvariantCulture, $"limit must be an integer between 1 and {MaxLimit} (00 §9.1)"),
                [new ErrorDetail("limit", "out_of_range")]);
        }

        limit = (int)parsed;

        return null;
    }

    private static string? Blank(string? value) => string.IsNullOrEmpty(value) ? null : value;
}
