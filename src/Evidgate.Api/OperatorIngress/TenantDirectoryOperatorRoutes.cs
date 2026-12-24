using Evidgate.Api.Endpoints;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Identity.Endpoints;
using Evidgate.Modules.Identity.Operators;
using Evidgate.Modules.Usage.Application.Queries;
using Evidgate.Modules.Usage.Contracts;
using Mediator;

namespace Evidgate.Api.OperatorIngress;

/// <summary>One organization-wide counter of the current period, as staff see it.</summary>
internal sealed record OperatorUsageMetric(
    string Metric,
    decimal? Used,
    decimal? Limit,
    string? LimitSource,
    DateTimeOffset? WarnedAt,
    DateTimeOffset? BlockedAt,
    string? UnavailableReason);

/// <summary>The organization's totals of the current period; no project, ledger line or source id.</summary>
internal sealed record OperatorUsageResponse(string Period, IReadOnlyList<OperatorUsageMetric> Metrics);

/// <summary>
/// The staff directory of organizations and one organization's usage totals. The directory is any signed-in
/// operator's and needs no grant; usage is the tenant's own summary read, run under a support grant naming
/// <c>usage:read</c>. Excluded from the served OpenAPI document.
/// </summary>
internal static class TenantDirectoryOperatorRoutes
{
    private const string Organizations = "/internal/operator/orgs";

    /// <summary>Maps the routes on the operator ingress.</summary>
    internal static void MapTenantDirectoryOperatorEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var directory = app.MapGroup("/internal/operator")
            .ExcludeFromDescription()
            .RequireOperatorAccess(OperatorAccess.Session)
            .AddEndpointFilter<ResultEndpointFilter>();
        directory.MapGet("/orgs", ListAsync);

        var tenant = app.MapGroup($"{Organizations}/{{{SupportOperatorRoutes.OrgParameter}:guid}}")
            .ExcludeFromDescription()
            .RequireOperatorAccess(OperatorAccess.TenantScoped)
            .AddEndpointFilter<ResultEndpointFilter>()
            .AddEndpointFilter<OperatorGrantFilter>();
        tenant.MapGet("/usage", UsageAsync)
            .RequireOperatorGrant(Permissions.Usage.Read, "usage_summary");
    }

    private static async Task<Result<OrganizationDirectoryPage>> ListAsync(
        HttpContext context, OrganizationDirectory directory) =>
        EdgeInputs.LimitError(context.Request.Query["limit"], out var limit) is { } error
            ? Result.Failure<OrganizationDirectoryPage>(error)
            : await directory
                .ListAsync(context, EdgeInputs.Cursor(context), limit, context.RequestAborted)
                .ConfigureAwait(false);

    private static async Task<Result<OperatorUsageResponse>> UsageAsync(
        Guid o, IMediator mediator, CancellationToken cancellationToken)
    {
        // The smallest project page: the summary's per-project rows are dropped below.
        var summary = await mediator
            .Send(new GetUsageSummaryQuery(o, ProjectId: null, Cursor: null, Limit: 1), cancellationToken)
            .ConfigureAwait(false);

        return summary.IsSuccess
            ? Result.Success(new OperatorUsageResponse(summary.Value.Period, [.. summary.Value.Metrics.Select(Totals)]))
            : Result.Failure<OperatorUsageResponse>(summary.Error!);
    }

    private static OperatorUsageMetric Totals(UsageSummaryMetricDto metric) =>
        new(
            metric.Metric,
            metric.Used,
            metric.Limit,
            metric.LimitSource,
            metric.WarnedAt,
            metric.BlockedAt,
            metric.UnavailableReason);
}
