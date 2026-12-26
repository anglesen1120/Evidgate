using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Healing.Application;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Evidgate.Modules.Healing.Endpoints;

/// <summary>
/// The AI opt-in routes of an org: the request, the four decisions and the read. Delegates only bind parameters and
/// read bodies under the route caps; authorization is the handlers' <c>[Permission]</c> (<c>healing:configure</c> on
/// the mutations, <c>healing:triage</c> or a member's <c>healing:configure</c> on the read) and the error envelope is
/// the host's.
/// </summary>
internal static class HealingOptInEndpoints
{
    /// <summary>Cap of the request route's body (the route's transport bound, the schema's <c>x-max-bytes</c>).</summary>
    internal const int MaxRequestBytes = 8192;

    /// <summary>Cap of the approve route's body.</summary>
    internal const int MaxApproveBytes = 1024;

    /// <summary>Cap of the reject and revoke routes' bodies.</summary>
    internal const int MaxCloseBytes = 2048;

    /// <summary>Maps the opt-in routes on the healing <c>/v1</c> group.</summary>
    /// <param name="group">The healing group.</param>
    internal static void MapHealingOptInEndpoints(this RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);

        group.MapGet("/orgs/{o}/healing/optin-requests", ListAsync)
            .Produces<HealingOptInPage>(StatusCodes.Status200OK)
            .WithSummary("Cursor page of the org's AI opt-in requests, newest first");

        group.MapPost("/orgs/{o}/healing/optin-requests", RequestAsync)
            .WithContractBodyLimit(ContractSchemaKeys.HealingOptInRequest)
            .Produces<HealingOptInView>(StatusCodes.Status201Created)
            // The bodiless 200 replaces the response ASP.NET would infer from the Result wrapper.
            .Produces(StatusCodes.Status200OK)
            .WithSummary("Request tenant consent to send healing context to the configured provider");

        group.MapPost("/orgs/{o}/healing/optin-requests/{id}/approve", ApproveAsync)
            .WithContractBodyLimit(ContractSchemaKeys.HealingOptInApprove)
            .Produces<HealingOptInView>(StatusCodes.Status200OK)
            .WithSummary("Approve an AI opt-in request as a different member acknowledging the test-data-only term");

        group.MapPost("/orgs/{o}/healing/optin-requests/{id}/reject", RejectAsync)
            .WithContractBodyLimit(ContractSchemaKeys.HealingOptInClose)
            .Produces<HealingOptInView>(StatusCodes.Status200OK)
            .WithSummary("Reject an AI opt-in request (the requester may self-withdraw)");

        group.MapPost("/orgs/{o}/healing/optin-requests/{id}/revoke", RevokeAsync)
            .WithContractBodyLimit(ContractSchemaKeys.HealingOptInClose)
            .Produces<HealingOptInView>(StatusCodes.Status200OK)
            .WithSummary("Revoke an active AI opt-in");
    }

    private static async Task<Result<HealingOptInPage>> ListAsync(
        Guid o,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var query = context.Request.Query;
        if (IncidentListRules.LimitError(query["limit"], out var limit) is { } limitError)
        {
            return Result.Failure<HealingOptInPage>(limitError);
        }

        if (query.TryGetValue("cursor", out var values) && values.Count != 1)
        {
            return Result.Failure<HealingOptInPage>(Error.Invalid(
                "cursor has an invalid value",
                [new ErrorDetail("cursor", "invalid_value")]));
        }

        var cursor = values.Count == 1 ? values[0] : null;
        return await mediator
            .Send(new ListHealingOptInsQuery(o, string.IsNullOrEmpty(cursor) ? null : cursor, limit), cancellationToken)
            .ConfigureAwait(false);
    }

    private static Task<Result<HealingOptInView>> RequestAsync(
        Guid o,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        ReadAndSendAsync(
            context,
            MaxRequestBytes,
            (body, key) => mediator.Send(new RequestHealingOptInCommand(o, body, key), cancellationToken),
            cancellationToken);

    private static Task<Result<HealingOptInView>> ApproveAsync(
        Guid o,
        Guid id,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        ReadAndSendAsync(
            context,
            MaxApproveBytes,
            (body, key) => mediator.Send(new ApproveHealingOptInCommand(o, id, body, key), cancellationToken),
            cancellationToken);

    private static Task<Result<HealingOptInView>> RejectAsync(
        Guid o,
        Guid id,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        ReadAndSendAsync(
            context,
            MaxCloseBytes,
            (body, key) => mediator.Send(new RejectHealingOptInCommand(o, id, body, key), cancellationToken),
            cancellationToken);

    private static Task<Result<HealingOptInView>> RevokeAsync(
        Guid o,
        Guid id,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        ReadAndSendAsync(
            context,
            MaxCloseBytes,
            (body, key) => mediator.Send(new RevokeHealingOptInCommand(o, id, body, key), cancellationToken),
            cancellationToken);

    private static async Task<Result<HealingOptInView>> ReadAndSendAsync(
        HttpContext context,
        int limit,
        Func<ReadOnlyMemory<byte>, string, ValueTask<Result<HealingOptInView>>> send,
        CancellationToken cancellationToken)
    {
        var key = context.Request.Headers["Idempotency-Key"].ToString();
        if (string.IsNullOrEmpty(key))
        {
            return Result.Failure<HealingOptInView>(Error.BadRequest(
                "the request needs an Idempotency-Key header",
                [new ErrorDetail("Idempotency-Key", "required")]));
        }

        var (bytes, tooLarge) = await HealingEndpoints.ReadBodyAsync(context, limit, cancellationToken)
            .ConfigureAwait(false);
        if (tooLarge is not null)
        {
            return Result.Failure<HealingOptInView>(tooLarge);
        }

        return await send(bytes, key).ConfigureAwait(false);
    }
}
