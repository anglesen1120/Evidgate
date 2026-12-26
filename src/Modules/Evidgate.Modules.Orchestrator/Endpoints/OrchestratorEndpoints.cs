using System.Globalization;
using System.Text.Json;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Endpoints;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Orchestrator.Application.Manifests;
using Evidgate.Modules.Orchestrator.Application.Queries;
using Evidgate.Modules.Orchestrator.Application.Runs;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Ingestion.Contracts;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Orchestrator.Endpoints;

/// <summary>Reads capped manifest and run bodies before binding; authorization and envelopes belong to the host pipeline.</summary>
public static partial class OrchestratorEndpoints
{
    /// <summary>The environment-revision transport cap (the schema's <c>x-max-bytes</c>).</summary>
    internal const int MaxEnvironmentBytes = 64 * 1024;

    /// <summary>The cap name a manifest over its byte budget carries in the 413 detail.</summary>
    internal const string ManifestBytesCap = "manifest_bytes";

    /// <summary>The run-create transport cap: the body is a manifest id, an optional release and components.</summary>
    internal const int MaxRunBytes = 64 * 1024;

    /// <summary>The cap name a run-create body over its transport cap carries in the 413 detail.</summary>
    internal const string RunBodyBytesCap = "run_body_bytes";

    /// <summary>
    /// The finalize transport cap (05.3.2 §5): the body is five scalars (<c>producer_id</c>, <c>shard</c>,
    /// <c>last_sequence</c>, <c>count</c>, <c>manifest_hash</c>), so 8 KiB is generous and still refuses an oversized
    /// body before it is buffered whole — the same bound-the-edge rule the manifest body cap follows.
    /// </summary>
    internal const int MaxFinalizeBytes = 8 * 1024;

    /// <summary>
    /// The cancel transport cap (05.4.1 §5): the body is one optional string of at most 1000 characters, so 4 KiB
    /// refuses an oversized body before it is buffered — the same bound-the-edge rule the manifest body cap follows.
    /// </summary>
    internal const int MaxCancelBytes = 4 * 1024;

    /// <summary>Default page size of the run list (00 §9.1, as every other cursor list).</summary>
    internal const int DefaultLimit = 50;

    /// <summary>Largest accepted page size (00 §9.1).</summary>
    internal const int MaxLimit = 200;

    /// <summary>Maps the routes and returns the <c>/v1</c> group so the host can apply its filters (00 §5.5 C8).</summary>
    public static RouteGroupBuilder MapOrchestratorEndpoints(this IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);

        var group = routes.MapGroup("/v1").WithTags("runs");

        group.MapPost("/projects/{p}/manifests", UploadManifestAsync)
            .WithHandlerOwnedBodyLimit()
            .Produces<ManifestAccepted>(StatusCodes.Status201Created)
            .Produces(StatusCodes.Status200OK)
            .WithSummary("Upload and verify a run manifest (05.1.1)");

        MapRerunRoute(group);

        group.MapPost("/projects/{p}/runs", CreateRunAsync)
            .WithHandlerOwnedBodyLimit()
            .Accepts<CreateRunRequest>("application/json")
            .Produces<RunCreated>(StatusCodes.Status201Created)
            .Produces(StatusCodes.Status200OK)
            .WithSummary("Create a run from a verified manifest in one transaction (05.2.1)");

        group.MapPost("/projects/{p}/environments/{e}/revisions", CreateEnvironmentRevisionAsync)
            .WithContractBodyLimit(ContractSchemaKeys.EnvironmentRevision)
            .Produces<EnvironmentRevisionCreated>(StatusCodes.Status201Created)
            .Produces<EnvironmentRevisionCreated>(StatusCodes.Status200OK)
            .WithSummary("Create an immutable, secret-free, hashed environment revision (05.1.2)");

        group.MapGet("/environment-revisions/{id}", GetEnvironmentRevisionAsync)
            .AllowApiToken()
            .Produces<EnvironmentRevisionDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status304NotModified)
            .WithSummary("One environment revision; ETag is its hash (05.1.2)");

        group.MapGet("/runs/{r}", GetRunAsync)
            .AllowApiToken()
            .Produces<RunStateDto>(StatusCodes.Status200OK)
            .WithSummary("One run's state, current evidence revision, version and purpose (05.3.1)");

        group.MapGet("/runs/{r}/attempts", ListRunAttemptsAsync)
            .AllowApiToken()
            .Produces<RunAttemptPage>(StatusCodes.Status200OK)
            .WithSummary("Cursor list of a run's attempts: raw and normalised status, retry chain, ready artifacts (F52)");

        group.MapGet("/runs/{run_id}/evidence-revisions", ListEvidenceRevisionsAsync)
            .AllowApiToken()
            .Produces<EvidenceRevisionPage>(StatusCodes.Status200OK)
            .WithSummary("Cursor list of a run's evidence revisions, newest first, with their live evaluation id (05.3.2)");

        // Cancel answers 202 on an accepted request and on a terminal no-op alike. The body is optional and is read as
        // raw bytes by the handler, so the accepted media type is declared with its own metadata (`isOptional`) instead
        // of a bound parameter — and the bodiless 200 pins the slot the framework would otherwise infer with the shared
        // Result schema, which the spec does not declare (ServedDocumentTests' invariant, the finalize route's note).
        group.MapPost("/runs/{r}/cancel", CancelRunAsync)
            .WithJsonBodyLimit()
            .WithMetadata(new AcceptsMetadata(["application/json"], typeof(CancelRunRequest), isOptional: true))
            .Produces(StatusCodes.Status202Accepted)
            .Produces(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status413PayloadTooLarge)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Record a cancel request: the run turns canceled now, execution stops on the configured windows (05.4.1)");

        // The route answers 202 only, but the framework infers a 200 from the bodiless Result the delegate returns
        // (the shared-kernel type, whose Error/SuccessValue members would then appear as contract schemas the spec does
        // not declare — ServedDocumentTests' invariant). Declaring the status with no type pins that slot to "no body",
        // the same way CiAdminEndpoints/MembershipEndpoints declare the bodiless Result routes they serve.
        group.MapPost("/runs/{r}/finalize", FinalizeShardAsync)
            .AllowAgent().AllowHostedJob()
            .WithJsonBodyLimit()
            .Accepts<object>("application/json")
            .Produces(StatusCodes.Status202Accepted)
            .Produces(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status413PayloadTooLarge)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Finalize a producer shard: bound identity, slot close and one reconcile trigger (05.3.2)");

        group.MapGet("/projects/{p}/runs", ListRunsAsync)
            .Produces<RunPage>(StatusCodes.Status200OK)
            .WithSummary("Cursor list of a project's runs, filtered by the recorded branch/PR/commit identity plus state, decision, rerun scope and parent run (05.2.2, F43)");

        group.MapGet("/projects/{p}/runs/decision-counts", ListRunDecisionCountsAsync)
            .Produces<RunDecisionCounts>(StatusCodes.Status200OK)
            .WithSummary("Counts of a project's runs by newest live decision since an instant, over a bounded scan");

        ReleaseEndpoints.Map(group);
        MapAgentPools(group);
        MapJobs(group);
        MapHostedOrigins(group);
        MapHostedRuns(group);

        return group;
    }

    private static async Task<Result<ManifestAccepted>> UploadManifestAsync(
        Guid p,
        HttpContext context,
        IRequestPrincipalAccessor principals,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        // A principal without a tenant must get the pipeline's 401 before body processing.
        if (principals.Current is null)
        {
            return Result.Failure<ManifestAccepted>(Unauthenticated);
        }
        RawBodyGuard.RequireResolvedTenant(context.RequestServices);

        AllowCounterToOwnTheRefusal(context);

        var manifestLimit = context.RequestServices.GetRequiredService<IOptions<IngestionLimits>>().Value.MaxManifestBytes;
        var (bytes, tooLarge) = await ReadBodyAsync(context, manifestLimit, ManifestBytesCap, cancellationToken).ConfigureAwait(false);
        if (tooLarge is not null)
        {
            EvidgateTelemetry.RecordManifestRejected(ContractValidationError.BodyTooLargeReason);
            return Result.Failure<ManifestAccepted>(tooLarge);
        }

        var result = await mediator.Send(new UploadManifestCommand(p, bytes, Sha256(bytes), IdempotencyKey(context)), cancellationToken)
            .ConfigureAwait(false);
        if (result.IsSuccess && result.SuccessValue is ManifestAccepted uploaded)
        {
            context.Response.Headers.ETag = $"\"{uploaded.ManifestHash}\"";
        }

        return result;
    }

    private static async Task<Result<RunCreated>> CreateRunAsync(
        Guid p,
        HttpContext context,
        IRequestPrincipalAccessor principals,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var principal = principals.Current;
        if (principal is null)
        {
            return Result.Failure<RunCreated>(Unauthenticated);
        }
        RawBodyGuard.RequireResolvedTenant(context.RequestServices);

        AllowCounterToOwnTheRefusal(context);

        var (bytes, tooLarge) = await ReadBodyAsync(context, MaxRunBytes, RunBodyBytesCap, cancellationToken).ConfigureAwait(false);
        if (tooLarge is not null)
        {
            return Result.Failure<RunCreated>(tooLarge);
        }

        var outcome = await mediator.Send(
            new CreateRunCommand(p, bytes, IdempotencyKey(context)),
            cancellationToken).ConfigureAwait(false);

        return outcome.IsSuccess
            ? Result.Success(outcome.Value.ToBody(), outcome.Status)
            : Result.Failure<RunCreated>(outcome.Error!);
    }

    private static async Task<Result<EnvironmentRevisionCreated>> CreateEnvironmentRevisionAsync(
        Guid p,
        string e,
        HttpContext context,
        IRequestPrincipalAccessor principals,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        if (principals.Current is null)
        {
            return Result.Failure<EnvironmentRevisionCreated>(Unauthenticated);
        }
        RawBodyGuard.RequireResolvedTenant(context.RequestServices);

        var (bytes, tooLarge) = await ReadBodyAsync(context, MaxEnvironmentBytes, null, cancellationToken).ConfigureAwait(false);
        if (tooLarge is not null)
        {
            return Result.Failure<EnvironmentRevisionCreated>(tooLarge);
        }

        var result = await mediator.Send(new CreateEnvironmentRevisionCommand(p, e, bytes, Sha256(bytes), IdempotencyKey(context)), cancellationToken)
            .ConfigureAwait(false);
        if (result.IsSuccess && result.SuccessValue is EnvironmentRevisionCreated created)
        {
            context.Response.Headers.ETag = $"\"{created.RevisionHash}\"";
        }

        return result;
    }

    internal static Error Unauthenticated => new(ApiErrorCode.Unauthenticated, "authentication is required", StatusCodes.Status401Unauthorized);

    /// <summary>
    /// 401 for a caller with no principal at all — no token and no session. The same code and wording the events route
    /// (<c>POST /v1/runs/{r}/events</c>) answers, so both producer write routes refuse the same callers identically: a
    /// resolved member session is <b>not</b> refused here, because the C2 pipeline's <c>event:write</c> check is what
    /// answers it (403, 00 §9.2) and an endpoint must not pre-empt the permission gate with a different status.
    /// </summary>
    private static Error UnauthenticatedProducer => new(
        ApiErrorCode.Unauthenticated,
        "no authenticated producer could be resolved",
        StatusCodes.Status401Unauthorized);

    internal static string Sha256(ReadOnlyMemory<byte> bytes) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes.Span));

    /// <summary>
    /// <c>POST /v1/runs/{r}/cancel</c> (05.4.1 §5): binds the path, the capped body and the caller's
    /// <c>Idempotency-Key</c>, then sends the one command — the handler owns the edge, the durable request row and the
    /// audit. A caller with no principal at all is 401 here, before a byte of the body is read; the C2 pipeline's
    /// <c>run:cancel</c> check answers a resolved member without it (403, 00 §9.2).
    /// </summary>
    private static async Task<Result> CancelRunAsync(
        Guid r,
        HttpContext context,
        IRequestPrincipalAccessor principals,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        if (principals.Current is null)
        {
            return Result.Failure(Unauthenticated);
        }
        RawBodyGuard.RequireResolvedTenant(context.RequestServices);

        var (bytes, tooLarge) = await ReadBodyAsync(context, MaxCancelBytes, null, cancellationToken).ConfigureAwait(false);
        if (tooLarge is not null)
        {
            return Result.Failure(tooLarge);
        }

        return await mediator.Send(new CancelRunCommand(r, bytes, IdempotencyKey(context)), cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task<Result> GetEnvironmentRevisionAsync(
        Guid id,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var result = await mediator.Send(new GetEnvironmentRevisionQuery(id), cancellationToken).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            return result;
        }

        // A revision never changes: its hash is its ETag, a matching If-None-Match is 304, and it caches privately for an
        // hour (bounded, so a revoked reader does not keep it for good).
        var tag = $"\"{result.Value.RevisionHash}\"";
        context.Response.Headers.ETag = tag;
        context.Response.Headers.CacheControl = "private, max-age=3600, immutable";
        var presented = context.Request.Headers.IfNoneMatch.ToString();
        var matches = presented.Length > 0 && presented.Split(',')
            .Select(candidate => candidate.Trim())
            .Any(candidate => candidate == "*" || (candidate.StartsWith("W/", StringComparison.Ordinal) ? candidate[2..] : candidate) == tag);

        return matches ? Result.Success(StatusCodes.Status304NotModified) : result;
    }

    /// <summary>
    /// <c>GET /v1/runs/{r}</c> (05.3.1 §5): the run's state, current evidence revision, version and purpose. The
    /// handler's <c>run:read</c> permission is the C2 pipeline's; an unknown, another tenant's or another project's
    /// run is its 404 <c>not_found</c>. No <c>ETag</c>: 05.3.1 §5 pins <c>If-Match</c> semantics to the transition
    /// command, and the body already carries the <c>version</c> a client echoes there.
    /// </summary>
    private static async Task<Result<RunStateDto>> GetRunAsync(
        Guid r,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.Send(new GetRunQuery(r), cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// <c>GET /v1/runs/{r}/attempts</c> (F52/S143; 09.3.1-T4's attempts table): the run's <c>case_attempt</c> rows in
    /// <c>(execution_key, attempt_no)</c> order. The delegate only binds and validates the 00 §9.1 query parameters —
    /// <c>limit</c> (1–200) and an opaque <c>cursor</c> — and the handler owns the run lookup, the project scope and
    /// the keyset page; a cursor this endpoint did not issue, and an out-of-range <c>limit</c>, are the handler's (and
    /// this delegate's) <c>422 request_invalid</c> with <c>details[].path</c> = <c>cursor</c> / <c>limit</c>. An
    /// unknown query parameter is ignored, as on every other list.
    /// </summary>
    private static async Task<Result<RunAttemptPage>> ListRunAttemptsAsync(
        Guid r,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        if (LimitError(context.Request.Query["limit"], out var limit) is { } error)
        {
            return Result.Failure<RunAttemptPage>(error);
        }

        return await mediator.Send(
            new ListRunAttemptsQuery(r, Blank(context.Request.Query["cursor"]), limit),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// <c>GET /v1/runs/{run_id}/evidence-revisions</c>: the run's <c>evidence_revision</c> rows, newest first. The
    /// delegate binds the 00 §9.1 query parameters and owns the one validation split the route documents: a
    /// <c>limit</c> that is not the canonical spelling of an integer (<c>abc</c>, <c>1.5</c>, <c> 5</c>, <c>+5</c>,
    /// <c>01</c>) is not a page size at all, so it is <c>400 request_invalid</c> here (the request itself is
    /// malformed, 00 §9.2), while an integer outside 1–200 — <c>-1</c> and <c>0</c> included — and a cursor this
    /// endpoint did not issue are the list convention's <c>422 request_invalid</c> with
    /// <c>details[].path</c> = <c>limit</c> / <c>cursor</c>. An unknown query parameter is ignored, as on every other
    /// list.
    /// </summary>
    private static async Task<Result<EvidenceRevisionPage>> ListEvidenceRevisionsAsync(
        Guid run_id,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        if (EvidenceRevisionLimitError(context.Request.Query["limit"], out var limit) is { } error)
        {
            return Result.Failure<EvidenceRevisionPage>(error);
        }

        return await mediator.Send(
            new ListEvidenceRevisionsQuery(run_id, Blank(context.Request.Query["cursor"]), limit),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The evidence-revisions page size: absent or blank keeps the default. A value that is not the canonical decimal
    /// spelling of an integer (letters, a fraction, padding, whitespace, a <c>+</c> sign) is the route's 400 —
    /// malformed, so the client can tell "not this number" from "this number is refused" — while a canonical integer
    /// outside 1–200, a negative one included, is the list 422 with <c>details[].path</c> = <c>limit</c>. Separate from
    /// <see cref="LimitError"/> because no other list distinguishes the two, and widening them all is not this route's
    /// change.
    /// </summary>
    private static Error? EvidenceRevisionLimitError(string? raw, out int limit)
    {
        limit = DefaultLimit;

        if (string.IsNullOrEmpty(raw))
        {
            return null;
        }

        // A sign is allowed so that `-1` reads as the integer it is and takes the range answer below, not the
        // malformed one; the canonical spelling check then refuses `+5` and `01`, whose integer value alone would
        // otherwise pass — the cursor codec applies the same rule in the handler.
        if (!int.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed)
            || !string.Equals(parsed.ToString(CultureInfo.InvariantCulture), raw, StringComparison.Ordinal))
        {
            return Error.BadRequest(
                "limit must be a canonical integer (00 §9.1); the request is malformed",
                [new ErrorDetail("limit", "malformed")]);
        }

        if (parsed < 1 || parsed > MaxLimit)
        {
            return Error.Invalid(
                string.Create(CultureInfo.InvariantCulture, $"limit must be an integer between 1 and {MaxLimit} (00 §9.1)"),
                [new ErrorDetail("limit", "out_of_range")]);
        }

        limit = parsed;

        return null;
    }

    /// <summary>
    /// <c>POST /v1/runs/{r}/finalize</c> (05.3.2 §5): a CI shard declares it has sent everything; the body is read
    /// with a hard 8 KiB cap and handed to the handler as bytes, because the five member shapes are the handler's.
    /// The read happens <b>before</b> <c>mediator.Send</c>, so up to 8 KiB is buffered for any resolved principal —
    /// the C2 pipeline's permission, scope and idempotency stages answer later, inside the send — and a caller
    /// with no principal or tenant is refused before a byte is read. The handler answers bodiless <c>202</c>:
    /// reconciliation is asynchronous.
    /// <para>
    /// The credential gate mirrors the events route exactly: a caller with no principal is <c>401 unauthenticated</c>
    /// here, before a byte of the body is read, and a resolved principal (a member session included) goes on to the
    /// pipeline, whose <c>event:write</c> permission is what refuses it (403 — the same answer the events route gives a
    /// viewer). The handler's own credential check stays as the fail-closed backstop for a principal that somehow
    /// reaches it without a token identity: the slot binding <b>is</b> that identity (05.3.2 §5, T9).
    /// </para>
    /// <para>
    /// The caller's identity (<c>CredentialId</c> and the CI run reference) travels with the command so the
    /// idempotency record is bound to it: another credential replaying this key with the same body is 409
    /// <c>idempotency_conflict</c>, never the stored <c>202</c> (see <see cref="FinalizeShardCommand.BodyHash"/>).
    /// </para>
    /// </summary>
    private static async Task<Result> FinalizeShardAsync(
        Guid r,
        HttpContext context,
        IRequestPrincipalAccessor principals,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        if (principals.Current is not { } principal)
        {
            return Result.Failure(UnauthenticatedProducer);
        }
        RawBodyGuard.RequireResolvedTenant(context.RequestServices);

        var (bytes, tooLarge) = await ReadBodyAsync(context, MaxFinalizeBytes, null, cancellationToken).ConfigureAwait(false);
        if (tooLarge is not null)
        {
            return Result.Failure(tooLarge);
        }

        return await mediator.Send(
            new FinalizeShardCommand(
                r,
                bytes,
                IdempotencyKey(context),
                principal.CredentialId),
            cancellationToken).ConfigureAwait(false);
    }

    internal static string? Blank(string? value) => string.IsNullOrEmpty(value) ? null : value;

    internal static Error? LimitError(string? raw, out int limit)
    {
        limit = DefaultLimit;

        if (string.IsNullOrEmpty(raw))
        {
            return null;
        }

        if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed < 1 || parsed > MaxLimit)
        {
            return Error.Invalid(
                string.Create(CultureInfo.InvariantCulture, $"limit must be an integer between 1 and {MaxLimit} (00 §9.1)"),
                [new ErrorDetail("limit", "out_of_range")]);
        }

        limit = parsed;

        return null;
    }

    /// <summary>
    /// Lifts the host's own request-body limit for a route whose body this class counts. The Kestrel default
    /// (30 000 000 bytes) sits below a manifest's configured cap, so it would answer a bare 413 that carries none of
    /// the detail the route publishes; with the feature cleared the counter below is what refuses the body, at the cap
    /// and with its detail. A feature the host has already made read-only is left as it is, and the counter still
    /// refuses at its own cap.
    /// </summary>
    internal static void AllowCounterToOwnTheRefusal(HttpContext context)
    {
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } feature)
        {
            feature.MaxRequestBodySize = null;
        }
    }

    /// <summary>The raw body, refused with 413 as soon as it passes <paramref name="limit"/> bytes (never buffered beyond it).</summary>
    /// <remarks>
    /// The read is a byte counter, not a length check: a body without a <c>Content-Length</c>, or one whose
    /// declared length lies about it, is refused at <c>limit + 1</c> bytes anyway, so the buffer never holds more
    /// than the cap plus one byte. A declared length over the cap is refused before a byte is read, and the detail
    /// then carries that declared length as the actual value. The buffer starts at the declared length plus one,
    /// but never larger than one read, and grows by doubling up to that same ceiling, so a body declaring a large
    /// length costs a small allocation until the bytes actually arrive.
    /// </remarks>
    internal static async Task<(ReadOnlyMemory<byte> Bytes, Error? TooLarge)> ReadBodyAsync(
        HttpContext context,
        long limit,
        string? cap,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        var tooLarge = (long? actual) => new Error(
            ApiErrorCode.PayloadTooLarge,
            "the request body is too large",
            StatusCodes.Status413PayloadTooLarge,
            Details: cap is null
                ? null
                : [new ErrorDetail(cap, ApiErrorCode.PayloadTooLarge, Limit: limit, Actual: actual)]);

        var declared = context.Request.ContentLength;
        if (declared > limit)
        {
            Record(cap);
            return (default, tooLarge(declared));
        }

        const int DeclaredStart = 64 * 1024;
        const int ChunkedStart = 16 * 1024;
        var ceiling = (int)Math.Min(limit + 1, int.MaxValue);
        var buffer = new byte[declared is { } known
            ? (int)Math.Min(Math.Min(known, ceiling - 1L) + 1, DeclaredStart)
            : Math.Min(ChunkedStart, ceiling)];
        var length = 0;
        while (true)
        {
            if (length == buffer.Length)
            {
                if (length > limit)
                {
                    Record(cap);
                    return (default, tooLarge(length));
                }

                Array.Resize(ref buffer, (int)Math.Min((long)buffer.Length * 2, ceiling));
            }

            var read = await context.Request.Body.ReadAsync(buffer.AsMemory(length), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            length += read;

            // A body at or past the cap is refused before the next read, so the stream is never pulled further
            // than the cap plus one byte whatever the loop's buffer arithmetic says.
            if (length > limit)
            {
                Record(cap);
                return (default, tooLarge(length));
            }
        }

        return (buffer.AsMemory(0, length), null);

        static void Record(string? name)
        {
            if (name is not null)
            {
                EvidgateTelemetry.RecordIngestCapExceeded(name);
            }
        }
    }

    internal static string IdempotencyKey(HttpContext context) => context.Request.Headers["Idempotency-Key"].ToString();
}
