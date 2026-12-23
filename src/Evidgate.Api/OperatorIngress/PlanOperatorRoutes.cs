using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Evidgate.Api.Endpoints;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Identity.Endpoints;
using Evidgate.Modules.Identity.Operators;
using Evidgate.Modules.Usage.Application.Plans;
using Evidgate.Modules.Usage.Domain;
using Evidgate.Modules.Usage.Infrastructure.Persistence;
using Microsoft.Net.Http.Headers;

namespace Evidgate.Api.OperatorIngress;

/// <summary>
/// The plan catalogue and an organization's plan assignment on the operator origin. Publishing is a platform command
/// of any signed-in operator; reading or changing an assignment needs a support grant naming <c>billing:write</c>,
/// which the database checks in the transaction of the call. Excluded from the served OpenAPI document.
/// </summary>
internal static class PlanOperatorRoutes
{
    private const string Operator = "/internal/operator";
    private const string Plans = "/plans";

    private static readonly Error SignInRequired = Error.Denied(
        "sign_in_required", "a plan change needs a sign-in from the last fifteen minutes; sign in again");

    /// <summary>Maps the plan routes on the operator ingress.</summary>
    internal static void MapPlanOperatorEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        // Each group ends above the route's last segment, so no template carries a trailing slash.
        var reads = app.MapGroup(Operator)
            .ExcludeFromDescription()
            .RequireOperatorAccess(OperatorAccess.Session)
            .AddEndpointFilter<ResultEndpointFilter>();
        reads.MapGet(Plans, ListAsync);
        reads.MapGet(Plans + "/{code}", HistoryAsync);

        var publish = app.MapGroup(Operator)
            .ExcludeFromDescription()
            .RequireOperatorStaffCommand()
            .AddEndpointFilter<ResultEndpointFilter>();
        publish.MapPut(Plans + "/{code}", PublishAsync).WithMetadata(Body);

        var assignment = app.MapGroup($"{Operator}/orgs/{{{SupportOperatorRoutes.OrgParameter}:guid}}")
            .ExcludeFromDescription()
            .RequireOperatorBillingGrant(Permissions.Billing.Write)
            .AddEndpointFilter<ResultEndpointFilter>();
        assignment.MapGet("/plan-assignment", ViewAsync);
        assignment.MapPut("/plan-assignment", AssignAsync).WithMetadata(Body);
    }

    private static RequestBodyLimitMetadata Body =>
        new(OperatorRequests.MaxBodyBytes, SchemaKey: null, HandlerOwned: false);

    private static async Task<Result<PlanRevisionPage>> ListAsync(
        HttpContext context, OperatorSessions sessions, OperatorSessionStore store)
    {
        if (sessions.PresentedHashes(context) is not { } hashes)
        {
            return Result.Failure<PlanRevisionPage>(SupportGrantRequests.Unauthenticated);
        }

        if (EdgeInputs.LimitError(context.Request.Query["limit"], out var limit) is { } error)
        {
            return Result.Failure<PlanRevisionPage>(error);
        }

        var after = EdgeInputs.Cursor(context);
        if (after is not null && !PlanTerms.IsCode(after))
        {
            return Result.Failure<PlanRevisionPage>(BadCursor);
        }

        var rows = await UsagePlanStore
            .ListAsync(store.DataSource, hashes, after, limit + 1, context.RequestAborted)
            .ConfigureAwait(false);
        return Result.Success(Page(rows, limit, last => last.Code));
    }

    private static async Task<Result<PlanRevisionPage>> HistoryAsync(
        string code, HttpContext context, OperatorSessions sessions, OperatorSessionStore store)
    {
        if (sessions.PresentedHashes(context) is not { } hashes)
        {
            return Result.Failure<PlanRevisionPage>(SupportGrantRequests.Unauthenticated);
        }

        if (EdgeInputs.LimitError(context.Request.Query["limit"], out var limit) is { } error)
        {
            return Result.Failure<PlanRevisionPage>(error);
        }

        long? before = null;
        if (EdgeInputs.Cursor(context) is { } cursor)
        {
            if (!long.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var seq))
            {
                return Result.Failure<PlanRevisionPage>(BadCursor);
            }

            before = seq;
        }

        IReadOnlyList<PlanRevisionView> rows = PlanTerms.IsCode(code)
            ? await UsagePlanStore
                .HistoryAsync(store.DataSource, hashes, code, before, limit + 1, context.RequestAborted)
                .ConfigureAwait(false)
            : [];

        if (before is null)
        {
            if (rows.Count == 0)
            {
                return Result.Failure<PlanRevisionPage>(Error.NotFound("no such plan"));
            }

            SetETag(context, rows[0].Id);
        }

        return Result.Success(Page(rows, limit, last => last.Revision.ToString(CultureInfo.InvariantCulture)));
    }

    private static async Task<Result<PlanRevisionView>> PublishAsync(
        string code, HttpContext context, OperatorSessions sessions, OperatorSessionStore store)
    {
        if (sessions.PresentedHashes(context) is not { } hashes
            || context.Items[OperatorIngressMiddleware.SessionItemKey] is not OperatorSession session)
        {
            return Result.Failure<PlanRevisionView>(SupportGrantRequests.Unauthenticated);
        }

        if (!PlanTerms.IsCode(code))
        {
            return Result.Failure<PlanRevisionView>(Error.Unprocessable(
                "invalid_plan_code", "a plan code is a lower-case letter, then letters, digits or '-', at most 63"));
        }

        if (PlatformSettingsOperatorRoutes.ExpectedRevision(context, out var expected) is { } precondition)
        {
            return Result.Failure<PlanRevisionView>(precondition);
        }

        if (await OperatorRequests.BodyAsync(context).ConfigureAwait(false) is not { } body)
        {
            return Result.Failure<PlanRevisionView>(OperatorRequests.InvalidBody(
                "the request body must be a JSON object with \"label\" and \"limits\""));
        }

        var terms = PlanTerms.Parse(body);
        if (!terms.IsSuccess)
        {
            return Result.Failure<PlanRevisionView>(terms.Error!);
        }

        var answer = await UsagePlanStore
            .PublishAsync(
                store.DataSource, hashes, code, expected, terms.Value, SupportRequestIds.RequestId,
                context.RequestAborted)
            .ConfigureAwait(false);

        switch (answer.Outcome)
        {
            case "published":
                SetETag(context, answer.RevisionId!.Value);
                return Result.Success(new PlanRevisionView(
                    answer.RevisionId.Value,
                    code,
                    answer.Seq!.Value,
                    terms.Value.Label,
                    PlanLimitView.Of(terms.Value.Results, terms.Value.AiCreditMicro),
                    session.OperatorId,
                    answer.CreatedAt!.Value));
            case "stale":
                SetETag(context, answer.RevisionId ?? Guid.Empty);
                return Result.Failure<PlanRevisionView>(Error.PreconditionFailed(
                    "the plan changed since you read it; read it again"));
            case "sign_in_required":
                return Result.Failure<PlanRevisionView>(SignInRequired);
            case "unauthenticated":
                return Result.Failure<PlanRevisionView>(SupportGrantRequests.Unauthenticated);
            default:
                throw new InvalidOperationException($"usage_plan_publish answered '{answer.Outcome}'");
        }
    }

    private static async Task<Result<PlanAssignmentView>> ViewAsync(
        Guid o, HttpContext context, OperatorSessions sessions, OperatorSessionStore store)
    {
        if (sessions.PresentedHashes(context) is not { } hashes)
        {
            return Result.Failure<PlanAssignmentView>(SupportGrantRequests.Unauthenticated);
        }

        var answer = await UsagePlanStore
            .ViewAsync(
                store.DataSource, hashes, o, SupportRequestIds.RequestId, SupportRequestIds.TraceId,
                context.RequestAborted)
            .ConfigureAwait(false);

        if (answer.View is not { } view)
        {
            return Result.Failure<PlanAssignmentView>(Refusal(answer.Outcome));
        }

        SetETag(context, view.Id ?? Guid.Empty);
        context.Response.Headers[SupportOperatorRoutes.AccessHeader] = answer.GrantId!.Value.ToString("D");
        return Result.Success(view);
    }

    private static async Task<Result<PlanAssignmentReceipt>> AssignAsync(
        Guid o, HttpContext context, OperatorSessions sessions, OperatorSessionStore store)
    {
        if (sessions.PresentedHashes(context) is not { } hashes)
        {
            return Result.Failure<PlanAssignmentReceipt>(SupportGrantRequests.Unauthenticated);
        }

        var key = EdgeInputs.IdempotencyKey(context);
        if (EdgeInputs.IdempotencyKeyError(key) is { } badKey)
        {
            return Result.Failure<PlanAssignmentReceipt>(badKey);
        }

        if (PlatformSettingsOperatorRoutes.ExpectedRevision(context, out var expected) is { } precondition)
        {
            return Result.Failure<PlanAssignmentReceipt>(precondition);
        }

        if (PlanRevisionOf(await OperatorRequests.BodyAsync(context).ConfigureAwait(false)) is not { } revision)
        {
            return Result.Failure<PlanAssignmentReceipt>(OperatorRequests.InvalidBody(
                "the request body must be a JSON object with \"plan_revision_id\""));
        }

        var answer = await UsagePlanStore
            .AssignAsync(
                store.DataSource,
                hashes,
                new PlanAssignCommand(
                    o,
                    expected,
                    Guid.CreateVersion7(),
                    revision,
                    key,
                    SHA256.HashData(Encoding.ASCII.GetBytes(revision.ToString("D"))),
                    SupportRequestIds.RequestId,
                    SupportRequestIds.TraceId),
                context.RequestAborted)
            .ConfigureAwait(false);

        if (answer.Receipt is { } receipt)
        {
            SetETag(context, receipt.Id);
            context.Response.Headers[SupportOperatorRoutes.AccessHeader] = receipt.SupportGrantId.ToString("D");
            return Result.Success(receipt);
        }

        if (answer.Outcome == "stale")
        {
            SetETag(context, answer.AssignmentId ?? Guid.Empty);
        }

        return Result.Failure<PlanAssignmentReceipt>(Refusal(answer.Outcome));
    }

    private static Error Refusal(string outcome) => outcome switch
    {
        "unauthenticated" => SupportGrantRequests.Unauthenticated,
        "sign_in_required" => SignInRequired,
        "grant_required" => SupportGrantAccess.NoGrant,
        "stale" => Error.PreconditionFailed("the assignment changed since you read it; read it again"),
        "unknown_revision" => Error.NotFound("no such plan revision"),
        "key_conflict" => Error.Conflict(
            ApiErrorCode.IdempotencyConflict, "the Idempotency-Key was used for a different request"),
        "unreconciled" => Error.Conflict(
            "plan_usage_unreconciled",
            "this month's result counter is above what the ledger holds; reconcile it before assigning a plan"),
        _ => throw new InvalidOperationException($"a plan function answered '{outcome}'"),
    };

    private static Guid? PlanRevisionOf(JsonElement? body) =>
        body is { ValueKind: JsonValueKind.Object } value
        && value.GetPropertyCount() == 1
        && value.TryGetProperty("plan_revision_id", out var id)
        && id.ValueKind == JsonValueKind.String
        && Guid.TryParseExact(id.GetString(), "D", out var revision)
            ? revision
            : null;

    private static Error BadCursor => Error.Invalid(
        "the cursor is not a value this endpoint issued", [new ErrorDetail("cursor", "malformed")]);

    private static PlanRevisionPage Page(
        IReadOnlyList<PlanRevisionView> rows, int limit, Func<PlanRevisionView, string> cursor) =>
        rows.Count <= limit
            ? new PlanRevisionPage(rows, null)
            : new PlanRevisionPage([.. rows.Take(limit)], cursor(rows[limit - 1]));

    private static void SetETag(HttpContext context, Guid revision) =>
        context.Response.Headers[HeaderNames.ETag] = $"\"{revision:D}\"";
}
