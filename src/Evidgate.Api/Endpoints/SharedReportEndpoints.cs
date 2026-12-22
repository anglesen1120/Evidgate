using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.BuildingBlocks.SharedKernel.Security;
using Evidgate.Modules.Authoring.Application.Reports;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Npgsql;

namespace Evidgate.Api.Endpoints;

/// <summary>
/// The anonymous shared-report read (<c>GET /v1/shared-report</c>): mapped without the tenant filter because the
/// opaque token names the tenant, the project and the share. The host applies the share headers and throttle filter
/// and the envelope filter; the delegate resolves the prefix, publishes the resolved tenant and service principal,
/// then sends one credential-authenticated query.
/// </summary>
internal static class SharedReportEndpoints
{
    /// <summary>The header a public reader presents the share token in; never the path or query.</summary>
    internal const string ShareTokenHeader = "X-Evidgate-Share-Token";

    /// <summary>
    /// Maps the anonymous shared-report read and returns its <c>/v1</c> group so the host applies the share headers
    /// and throttle filter and the envelope filter (no tenant filter: the route resolves its own tenant).
    /// </summary>
    /// <param name="routes">The host's endpoint route builder.</param>
    public static RouteGroupBuilder MapSharedReportEndpoints(this IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);

        var group = routes.MapGroup("/v1");

        group.MapGet("/shared-report", SharedReportAsync)
            .Produces<SharedTestReportDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status429TooManyRequests)
            .Produces(StatusCodes.Status503ServiceUnavailable)
            .WithSummary("Read the one report a share token points at, with no session");

        return group;
    }

    private static async Task<Result<SharedTestReportDto>> SharedReportAsync(
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        var services = context.RequestServices;
        var shareTokens = services.GetRequiredService<IShareTokens>();
        var resolver = services.GetRequiredService<ReportShareResolver>();
        var tenantSetter = services.GetRequiredService<IRequestTenantContextSetter>();
        var principalSetter = services.GetRequiredService<IRequestPrincipalSetter>();

        // A malformed token never reaches the database: nothing to look up.
        var presented = context.Request.Headers[ShareTokenHeader].ToString();
        if (!shareTokens.TryParse(presented, out var prefix, out var secret))
        {
            return Result.Failure<SharedTestReportDto>(TestReportShareErrors.SharedReportNotFound);
        }

        try
        {
            var resolved = await resolver.ResolveAsync(prefix, cancellationToken).ConfigureAwait(false);
            if (resolved is null)
            {
                return Result.Failure<SharedTestReportDto>(TestReportShareErrors.SharedReportNotFound);
            }

            using var tenantScope = tenantSetter.Publish(resolved.OrgId, resolved.ProjectId);
            using var principalScope = principalSetter.Publish(
                RequestPrincipal.Service(resolved.ProjectId, [], resolved.ShareId.ToString("D")));

            return await mediator.Send(
                new ReadSharedTestReportQuery(resolved.ProjectId, resolved.ShareId, secret),
                cancellationToken).ConfigureAwait(false);
        }
        catch (NpgsqlException) when (!cancellationToken.IsCancellationRequested)
        {
            return Result.Failure<SharedTestReportDto>(TestReportShareErrors.StoreUnavailable);
        }
        catch (TimeoutException)
        {
            return Result.Failure<SharedTestReportDto>(TestReportShareErrors.StoreUnavailable);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // A cancellation the request did not ask for is a database command timeout, not a client that left.
            return Result.Failure<SharedTestReportDto>(TestReportShareErrors.StoreUnavailable);
        }
    }
}
