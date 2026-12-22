using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Microsoft.AspNetCore.Http;

namespace Evidgate.Modules.Authoring.Application.Reports;

/// <summary>The refusals of the report share routes and of the public read.</summary>
internal static class TestReportShareErrors
{
    /// <summary>503 <c>unavailable</c>: no credential key material is configured, so no link can be issued.</summary>
    internal static Error NotConfigured { get; } = new(
        ApiErrorCode.Unavailable,
        "report sharing is not configured on this deployment",
        StatusCodes.Status503ServiceUnavailable,
        Retryable: true);

    /// <summary>503 <c>unavailable</c>: the platform-wide prefix index rejected the draw; nothing was written.</summary>
    internal static Error MintingUnavailable { get; } = new(
        ApiErrorCode.Unavailable,
        "the share link could not be issued; retry",
        StatusCodes.Status503ServiceUnavailable,
        Retryable: true);

    /// <summary>503 <c>unavailable</c>: the store could not answer; retry shortly.</summary>
    internal static Error StoreUnavailable { get; } = new(
        ApiErrorCode.Unavailable,
        "the service cannot answer right now; retry shortly",
        StatusCodes.Status503ServiceUnavailable,
        Retryable: true);

    /// <summary>404: a report of another project or tenant, or an unknown id, answers like a missing one.</summary>
    internal static Error ReportNotFound { get; } = AuthoringErrors.NotFound("the report does not exist in this project");

    /// <summary>404: no such link on this report.</summary>
    internal static Error ShareNotFound { get; } = AuthoringErrors.NotFound("the share link does not exist in this report");

    /// <summary>
    /// The one refusal of the public read: malformed, unknown, expired and revoked tokens, and a failed HMAC check,
    /// all answer this same error instance so their status, body and headers are byte-identical.
    /// </summary>
    internal static Error SharedReportNotFound { get; } = Error.NotFound("no shared report with that token");
}
