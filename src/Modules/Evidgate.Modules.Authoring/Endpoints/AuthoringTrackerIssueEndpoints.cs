using System.Globalization;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Pipeline.Endpoints;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Trackers.Application;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Evidgate.Modules.Authoring.Endpoints;

/// <summary>
/// Write consent on a tracker connection and filing one bug from a failed result. All are for signed-in members: no
/// project API token reaches them.
/// </summary>
internal static class AuthoringTrackerIssueEndpoints
{
    private const int MaxBodyBytes = 4096;
    private const int MaxIdempotencyKey = 128;

    internal static void MapAuthoringTrackerIssueEndpoints(RouteGroupBuilder v1)
    {
        ArgumentNullException.ThrowIfNull(v1);

        v1.MapPost("/projects/{p}/tracker-connections/{c}/write-consent", AuthorizeWriteAsync)
            .WithoutRequestBody()
            .Produces<TrackerAuthorizeResponse>(StatusCodes.Status200OK)
            .WithSummary("Start the consent that lets this connection create issues; answers the provider's consent URL");

        v1.MapDelete("/projects/{p}/tracker-connections/{c}/write-consent", WithdrawWriteAsync)
            .WithoutRequestBody()
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status200OK)
            .WithSummary("Stop this connection creating issues")
            .WithDescription(
                "Issue creation is turned off at once and the stored tokens, which could write, are erased; the "
                + "connection then needs to be authorised again (needs_reauth) before it reads.");

        v1.MapPost("/projects/{p}/tracker/issues/preview", PreviewAsync)
            .WithJsonBodyLimit()
            .Accepts<TrackerIssuePreviewRequest>("application/json")
            .Produces<TrackerIssuePreviewDto>(StatusCodes.Status200OK)
            .WithSummary("Exactly what filing this failed result would send; nothing is stored or sent");

        v1.MapPost("/projects/{p}/tracker/issues", CreateAsync)
            .WithJsonBodyLimit()
            .Accepts<TrackerIssueCreateRequest>("application/json")
            .Produces<TrackerIssueCreateResponse>(StatusCodes.Status200OK)
            .WithSummary("File one bug from a failed result, or continue the filing that already holds it");

        v1.MapGet("/projects/{p}/tracker/issues/{operationId}", ReadAsync)
            .DenyApiToken()
            .Produces<TrackerIssueOperationDto>(StatusCodes.Status200OK)
            .WithSummary("One filing as it stands; calls no tracker");
    }

    private static async Task<Result<TrackerAuthorizeResponse>> AuthorizeWriteAsync(
        Guid p, Guid c, HttpContext context, IMediator mediator, CancellationToken cancellationToken)
    {
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);
        NoStore(context);

        return await mediator.Send(new AuthorizeTrackerWriteCommand(p, c), cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result> WithdrawWriteAsync(
        Guid p, Guid c, HttpContext context, IMediator mediator, CancellationToken cancellationToken)
    {
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);
        NoStore(context);

        return await mediator.Send(
            new WithdrawTrackerWriteCommand(p, c, AuthoringEndpointSupport.IdempotencyKey(context)),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Result<TrackerIssuePreviewDto>> PreviewAsync(
        Guid p, HttpContext context, IMediator mediator, CancellationToken cancellationToken)
    {
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);
        NoStore(context);

        var input = await ReadInputAsync(context, TrackerIssueInput.PreviewMembers, withHash: false, cancellationToken)
            .ConfigureAwait(false);
        if (!input.IsSuccess)
        {
            return Result.Failure<TrackerIssuePreviewDto>(input.Error!);
        }

        var preview = await mediator.Send(
            new PreviewTrackerIssueQuery(p, input.Value.ConnectionId, input.Value.Source), cancellationToken)
            .ConfigureAwait(false);
        return preview.IsSuccess
            ? Result.Success(new TrackerIssuePreviewDto(
                TrackerProviders.ToWire(preview.Value.Provider),
                preview.Value.Draft.Title,
                preview.Value.Draft.Description,
                preview.Value.Draft.EvidenceUrl.AbsoluteUri,
                preview.Value.Draft.ContentHash))
            : Result.Failure<TrackerIssuePreviewDto>(preview.Error!);
    }

    // Provider calls sit between units of work, so this is not one mediator message (see TrackerFilingService).
    private static async Task<Result<TrackerIssueCreateResponse>> CreateAsync(
        Guid p, HttpContext context, CancellationToken cancellationToken)
    {
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);
        NoStore(context);

        var key = AuthoringEndpointSupport.IdempotencyKey(context);
        if (string.IsNullOrWhiteSpace(key) || key.Length > MaxIdempotencyKey)
        {
            return Result.Failure<TrackerIssueCreateResponse>(Error.BadRequest(
                "Idempotency-Key must be 1..128 characters",
                [new ErrorDetail("/Idempotency-Key", string.IsNullOrWhiteSpace(key) ? "required" : "too_long")]));
        }

        var input = await ReadInputAsync(context, TrackerIssueInput.CreateMembers, withHash: true, cancellationToken)
            .ConfigureAwait(false);
        if (!input.IsSuccess)
        {
            return Result.Failure<TrackerIssueCreateResponse>(input.Error!);
        }

        var services = context.RequestServices;
        var outcome = await services.GetRequiredService<TrackerFilingService>()
            .FileAsync(
                new ReserveTrackerIssueCommand(
                    p, input.Value.ConnectionId, input.Value.Source, input.Value.ContentHash, key),
                services.GetRequiredService<ITrackerFilingBudget>(),
                cancellationToken)
            .ConfigureAwait(false);
        if (outcome.RetryAfterSeconds is { } seconds)
        {
            context.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        }

        return outcome.Result.IsSuccess
            ? Result.Success(ToCreateResponse(outcome.Result.Value, outcome.AlreadyFiled, context))
            : Result.Failure<TrackerIssueCreateResponse>(outcome.Result.Error!);
    }

    private static async Task<Result<TrackerIssueOperationDto>> ReadAsync(
        Guid p, Guid operationId, HttpContext context, IMediator mediator, CancellationToken cancellationToken)
    {
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);
        NoStore(context);

        var view = await mediator.Send(new ReadTrackerFilingQuery(p, operationId), cancellationToken).ConfigureAwait(false);
        return view.IsSuccess
            ? Result.Success(ToDto(view.Value.Operation, context))
            : Result.Failure<TrackerIssueOperationDto>(view.Error!);
    }

    private static void NoStore(HttpContext context) => context.Response.Headers.CacheControl = "no-store";

    private static async Task<Result<TrackerIssueInput>> ReadInputAsync(
        HttpContext context, string[] members, bool withHash, CancellationToken cancellationToken)
    {
        var (body, error) = await AuthoringEndpointSupport.ReadBodyAsync(context, MaxBodyBytes, cancellationToken)
            .ConfigureAwait(false);
        error ??= AuthoringEndpointSupport.UnknownMembers(body, members, "tracker issue");
        return error is not null ? Result.Failure<TrackerIssueInput>(error) : TrackerIssueInput.Parse(body, withHash);
    }

    private static TrackerIssueOperationDto ToDto(TrackerIssueOperation operation, HttpContext context) => new(
        operation.Id,
        operation.ConnectionId,
        operation.StateAt(context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow()),
        operation.RefusalReason,
        operation.IssueKey,
        operation.TrackerItemId,
        operation.ReservedAt);

    private static TrackerIssueCreateResponse ToCreateResponse(
        TrackerIssueOperation operation, bool alreadyFiled, HttpContext context)
    {
        var dto = ToDto(operation, context);
        return new(
            dto.Id, dto.ConnectionId, dto.State, dto.RefusalReason, dto.IssueKey, dto.TrackerItemId, dto.ReservedAt, alreadyFiled);
    }
}
