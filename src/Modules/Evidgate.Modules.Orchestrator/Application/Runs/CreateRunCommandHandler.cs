using Evidgate.BuildingBlocks.SharedKernel.Serialization;
using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.Canonicalization;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Catalog.Contracts;
using Evidgate.Modules.Evidence.Contracts;
using Evidgate.Modules.Ingestion.Contracts;
using Evidgate.Modules.Orchestrator.Application.Manifests;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;
using Evidgate.Modules.Policy.Contracts;
using Mediator;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Evidgate.Modules.Orchestrator.Application.Runs;
/// <summary>
/// Handler of <see cref="CreateRunCommand"/> (05.2.1-T1): validate the body, load the manifest, check its suite and
/// environment revisions resolve, derive the planned executions (server-side <c>execution_key</c>), resolve the active
/// policy revision the run pins (07.1.1-T4.2, through <see cref="IPolicyContracts"/>), then write <c>run</c> + one
/// <c>planned_execution</c> per manifest entry + one <c>producer_slot</c> per shard (through
/// <see cref="IProducerRegistry"/>) + the <c>run.created</c> outbox row — all in the one C2 tenant transaction. Any
/// failure <see cref="Result"/> or exception leaves no row (00 §5.5 C1/C7/D2, AC2). The C2 idempotency stage claims the
/// <c>Idempotency-Key</c> in that same transaction (05.2.1-T2), so the <c>idempotency_record</c> commits or rolls back
/// with the run and a replayed request writes nothing.
/// </summary>
/// <remarks>
/// [DECISION] the collection deadline is computed on the database clock (<c>now()</c> inside the INSERT), the same
/// clock <c>created_at</c> defaults to, so the two can never disagree; [DECISION] the outbox task type is
/// <c>orchestrator.run.created</c> with no handler yet — the worker's claimer filters on its handler set, so the row
/// stays <c>queued</c> until 05.3.1 registers one (01.5.1 §11); [DECISION] <c>components</c> is capped at 8 KiB
/// serialised, stricter than the column's 64 KiB CHECK; [DECISION] a manifest whose <c>environment_revision_id</c> is
/// null is refused 422 because <c>run.environment_revision_id</c> is NOT NULL; [DECISION] the pinned policy values are
/// read once, before the run INSERT, and written once — nothing updates <c>run.policy_revision_id</c>,
/// <c>collection_deadline_at</c> or <c>late_window_minutes</c> afterwards (FR-07-2), so a later activation never moves
/// an existing run's pin. [DECISION] the <c>purpose: "replay"</c> path is inert until 08.4.3: no replay-grant reader
/// exists (<c>Evidgate.Modules.Healing.Contracts</c> declares only an empty <c>IHealing</c>), so the handler refuses
/// every replay request 422 (<c>replay_release_not_allowed</c> first, then <c>replay_grant_invalid</c>) and adds no
/// reader of its own; the columns (<c>run.purpose</c>, <c>run.replay_grant_id</c>, migration 0031) stay at their
/// defaults and are immutable because the app role holds no UPDATE on them (05.3.1 owns the read model and MUST NOT
/// grant UPDATE on <c>purpose</c>/<c>replay_grant_id</c>). [DECISION] a run's ref identity is the body's declared
/// <c>ref</c> block alone: every stored member is labelled <c>unverified_ref</c> (05.2.2 AC1–AC3), the effective
/// values are shape-checked before any write, and <c>ref_name</c>/the shas are never logged (only the run id and
/// <c>ref_kind</c>, 05.2.2 §8).
/// </remarks>
[AuditedAction("run.create")]
[Permission(Permissions.Run.Create)]
internal sealed partial class CreateRunCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    ICatalogContracts catalog,
    IPolicyContracts policies,
    RunWriter writer,
    ICaptureOptionsReader captureOptionsReader,
    IOutboxWriter outbox,
    Lazy<ContractSchemaSet> schemas,
    IOptions<RunsOptions> options,
    IOptions<IngestionLimits> ingestionLimits,
    IAuditTrail audit,
    IRunScriptPins runPins)
    : ICommandHandler<CreateRunCommand, Result<RunCreateOutcome>>
{
    /// <summary>The largest serialised <c>components</c> object accepted (stricter than the column's 64 KiB CHECK).</summary>
    internal const int MaxComponentsBytes = 8 * 1024;

    /// <summary>The longest <c>release</c> name, in code points (Postgres <c>char_length</c> semantics).</summary>
    internal const int MaxReleaseRunes = 128;

    /// <summary>The most <c>script_revisions</c> entries a run may pin.</summary>
    internal const int MaxScriptPins = 200;

    /// <summary>
    /// The largest absolute decimal exponent a numeric literal in <c>components</c> may carry. PostgreSQL stores
    /// <c>jsonb</c> numbers as <c>numeric</c>, whose exponent is bounded (about 131072 digits before the radix point
    /// and 16383 after); a literal such as <c>1e9999999</c> is a handful of bytes but the cast raises SQLSTATE 22003,
    /// which would surface as a 500. This bound sits far inside those limits and far above anything component
    /// metadata holds, so it refuses only values the database cannot store.
    /// </summary>
    internal const long MaxComponentNumberExponent = 1000;

    internal const string UnknownCaseRevision = "unknown_case_revision";
    internal const string UnknownSuiteRevision = "unknown_suite_revision";
    internal const string UnknownEnvironmentRevision = "unknown_environment_revision";
    internal const string InvalidVariant = "invalid_variant";
    internal const string InvalidValue = "invalid_value";

    /// <summary>The default run <c>purpose</c> when the body omits it: a fresh run (05.2.1-T5).</summary>
    internal const string RegularPurpose = "regular";

    /// <summary>A run that replays a stored run's inputs (05.2.1-T5); refused until the grant store lands with 08.4.3.</summary>
    internal const string ReplayPurpose = "replay";

    /// <summary>The planned_execution unique constraint a 23505 on the execution key names (migration 0031).</summary>
    internal const string ExecutionKeyConstraint = "planned_execution_run_execution_key";

    /// <inheritdoc />
    public async ValueTask<Result<RunCreateOutcome>> Handle(CreateRunCommand command, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Orchestrator, nameof(CreateRunCommand));

        if (OrchestratorScope.Project(command.ProjectId, principals, tenant) is { } mismatch)
        {
            return Result.Failure<RunCreateOutcome>(mismatch);
        }

        // (1) body: parse, reject unknown members, then the field rules. Nothing is written before this passes.
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(command.Body);
        }
        catch (JsonException)
        {
            return BodyInvalid("the request body is not JSON", [new ErrorDetail(string.Empty, ApiErrorCode.RequestInvalid)]);
        }

        using var parsed = document;
        var body = parsed.RootElement;
        if (body.ValueKind != JsonValueKind.Object)
        {
            return BodyInvalid("the request body must be a JSON object", [new ErrorDetail(string.Empty, ApiErrorCode.RequestInvalid)]);
        }

        if (UnstorableJsonText.HasUnstorableText(body))
        {
            // Checked before any member name is read (a lone-surrogate name throws on read): neither the canonical form
            // nor jsonb can carry a lone surrogate or a NUL.
            return BodyInvalid("the request body carries text that cannot be stored", [new ErrorDetail(string.Empty, InvalidValue)]);
        }

        foreach (var member in body.EnumerateObject())
        {
            if (member.Name is not ("manifest_id" or "release" or "release_id" or "components" or "purpose" or "replay_grant_id" or "ref" or "origin" or "script_revisions"))
            {
                return BodyInvalid("the request body carries an unknown field", [new ErrorDetail(RequestMemberPath.ForUnknown(member.Name), "additional_properties")]);
            }
        }

        if (!body.TryGetProperty("manifest_id", out var manifestElement)
            || manifestElement.ValueKind != JsonValueKind.String
            || !manifestElement.TryGetGuid(out var manifestId))
        {
            return BodyInvalid("manifest_id is required", [new ErrorDetail("/manifest_id", "required")]);
        }

        var (release, releaseRefusal) = ParseReleaseName(body);
        if (releaseRefusal is not null)
        {
            return Result.Failure<RunCreateOutcome>(releaseRefusal);
        }

        // (1b) the replay members (05.2.1-T5): purpose defaults to `regular` and replay_grant_id is meaningful only for
        // a replay run. Both are parsed here, after the release check and before any database read, and a replay request
        // is refused by the ordered checks below before the regular path (components, release_unresolvable) runs.
        var purpose = RegularPurpose;
        if (body.TryGetProperty("purpose", out var purposeElement))
        {
            if (purposeElement.ValueKind != JsonValueKind.String)
            {
                return BodyInvalid("purpose must be a string", [new ErrorDetail("/purpose", InvalidValue)]);
            }

            purpose = purposeElement.GetString()!;
            if (purpose is not (RegularPurpose or ReplayPurpose))
            {
                return BodyInvalid(
                    $"purpose must be \"{RegularPurpose}\" or \"{ReplayPurpose}\"",
                    [new ErrorDetail("/purpose", InvalidValue)]);
            }
        }

        Guid? replayGrantId = null;
        if (body.TryGetProperty("replay_grant_id", out var grantElement))
        {
            if (grantElement.ValueKind != JsonValueKind.String || !grantElement.TryGetGuid(out var grantId))
            {
                return BodyInvalid("replay_grant_id must be a UUID", [new ErrorDetail("/replay_grant_id", InvalidValue)]);
            }

            replayGrantId = grantId;
        }

        if (purpose == ReplayPurpose)
        {
            // A replay run re-executes a stored run's inputs, so it may not also name a release — by legacy name or by
            // id; this refusal wins over the grant check below. The member is checked on the body, before its shape.
            if (release is not null || body.TryGetProperty("release_id", out _))
            {
                return Result.Failure<RunCreateOutcome>(OrchestratorErrors.ReplayReleaseNotAllowed);
            }

            // AC8: the replay_grant store lands with 08.4.3, so no grant resolves at this milestone — with or without a
            // well-formed replay_grant_id — and the request is refused before any manifest read. The id is still parsed
            // above, so a malformed one is request_invalid rather than this code.
            return Result.Failure<RunCreateOutcome>(OrchestratorErrors.ReplayGrantInvalid);
        }

        if (replayGrantId is not null)
        {
            // A grant id is meaningful only for a replay run.
            return BodyInvalid("replay_grant_id is only valid for a replay run", [new ErrorDetail("/replay_grant_id", InvalidValue)]);
        }

        // (1b3) the caller-declared origin and the script revisions the run pins: shape only here, before the
        // database reads. An origin other than ci or local is refused; approval of each pin is decided below.
        var (origin, originRefusal) = ParseOrigin(body);
        if (originRefusal is not null)
        {
            return Result.Failure<RunCreateOutcome>(originRefusal);
        }

        var (scriptPins, pinsRefusal) = ParseScriptRevisions(body);
        if (pinsRefusal is not null)
        {
            return Result.Failure<RunCreateOutcome>(pinsRefusal);
        }

        var (components, componentsRefusal) = ParseComponents(body);
        if (componentsRefusal is not null)
        {
            return Result.Failure<RunCreateOutcome>(componentsRefusal);
        }

        // (1b2) the release the run wants to be bound to. Shape only here — the uuid and nothing else — because an
        // unknown, foreign or draft release is a database answer (404/422) that needs the tenant scope below.
        var (releaseId, releaseIdError) = RunReleaseBinding.ParseReleaseId(body);
        if (releaseIdError is not null)
        {
            return Result.Failure<RunCreateOutcome>(releaseIdError);
        }

        // (1c) the run-identity block (05.2.2-T1.3, AC4): shape-checked here — before the database reads below and long
        // before the write. An invalid member is 422 request_invalid naming its pointer, exactly like the rest of
        // this body parse.
        var (bodyRef, refErrors) = RunIdentityRules.ParseBodyRef(body);
        if (refErrors.Count > 0)
        {
            return BodyInvalid("the request body carries an invalid ref", refErrors);
        }

        // The legacy `release` name stays permanently unresolvable: a release is addressed by id, and a name would make
        // the binding depend on a mutable lookup rather than the immutable row the caller chose.
        if (release is not null)
        {
            return Result.Failure<RunCreateOutcome>(OrchestratorErrors.ReleaseUnresolvable);
        }

        var orgId = scopes.Require().OrgId;

        // (2) the manifest, by id and project; RLS makes another tenant's invisible, so unknown and foreign are one 404.
        var manifest = await db.QuerySingleOrDefaultAsync<ManifestRow>(
            OrchestratorSql.RunManifest,
            new { org_id = orgId, project_id = command.ProjectId, manifest_id = manifestId },
            cancellationToken).ConfigureAwait(false);
        if (manifest is null)
        {
            return Result.Failure<RunCreateOutcome>(OrchestratorErrors.ManifestNotFound);
        }

        if (manifest.EnvironmentRevisionId is not { } environmentRevisionId)
        {
            // run.environment_revision_id is NOT NULL, so a manifest with no environment cannot create a run.
            return ManifestInvalid([new ErrorDetail("/environment_revision_id", UnknownEnvironmentRevision)]);
        }

        // (3) the suite and environment revisions must resolve in this project before any write (AC5).
        var revisions = await db.QuerySingleOrDefaultAsync<RevisionRow>(
            OrchestratorSql.RunRevisionTargets,
            new
            {
                org_id = orgId,
                project_id = command.ProjectId,
                suite_revision_id = manifest.SuiteRevisionId,
                environment_revision_id = environmentRevisionId,
            },
            cancellationToken).ConfigureAwait(false);
        if (revisions is null || !revisions.SuiteKnown)
        {
            return ManifestInvalid([new ErrorDetail("/suite_revision_id", UnknownSuiteRevision)]);
        }

        if (!revisions.EnvironmentKnown)
        {
            return ManifestInvalid([new ErrorDetail("/environment_revision_id", UnknownEnvironmentRevision)]);
        }

        // (4) derive the planned executions (server-side execution_key, shard assignment) before any write.
        var (planned, refusal) = await RunPlanDeriver.DeriveAsync(
            catalog, command.ProjectId, manifest.Document, ingestionLimits.Value, cancellationToken).ConfigureAwait(false);
        if (refusal is not null)
        {
            return Result.Failure<RunCreateOutcome>(refusal);
        }

        var set = planned!;

        // (5) the policy revision the run pins (07.1.1-T4.2, FR-07-2). The active revision's id is stored on
        // run.policy_revision_id, and the two values its body sets replace the EVIDGATE:Runs defaults; a project with no
        // active revision keeps the defaults and a null pin. The read is one lock-free statement inside this same tenant
        // transaction (finding F4): it takes no project row lock, so this run create never holds the row a concurrent
        // activation locks FOR NO KEY UPDATE, and a pin of the revision active at this transaction's commit is the
        // expected READ COMMITTED ordering.
        var activePolicy = await policies.GetActivePolicyAsync(command.ProjectId, cancellationToken).ConfigureAwait(false);
        var collectionTimeout = activePolicy?.CollectionTimeoutMinutes is { } policyTimeout
            ? TimeSpan.FromMinutes(policyTimeout)
            : options.Value.DefaultCollectionTimeout;
        var lateWindowMinutes = activePolicy?.LateWindowMinutes ?? options.Value.DefaultLateWindowMinutes;

        // (5b) the identity this run records (05.2.2-T1.3, AC4). Every ref member a producer supplies is only
        // declared, never verified: the credential carries no ref claim, so the body is the sole source and
        // `unverified_ref` is set whenever any member is stored. Reads only — nothing is written before the
        // identity passes the effective-value check.
        var identity = RunIdentityRules.Resolve(bodyRef);
        if (RunIdentityRules.EffectiveViolation(identity) is { } violation)
        {
            // The body-only path: a `pull_request` kind without a number is not a usable identity (AC4).
            return BodyInvalid("the run identity is invalid", [violation]);
        }

        // (5c) a fork run's identity is advisory-only, so it may not be pinned to a release; the refusal runs before
        // the release read and long before the writes, so a fork request leaves nothing behind.
        if (identity.IsFork && releaseId is not null)
        {
            return Result.Failure<RunCreateOutcome>(OrchestratorErrors.ForkRunNotBindable);
        }

        // (5d) the release the run asks to be bound to: resolved inside this project before any write, so an unknown,
        // foreign or draft release leaves no run, execution or slot behind. A release that resolves but shares no
        // digest never refuses the run — the binding is partial or empty, and the mismatch is read back from the pair.
        var (bindReleaseId, releaseError) = await RunReleaseBinding
            .ResolveAsync(releaseId, command.ProjectId, orgId, db, cancellationToken)
            .ConfigureAwait(false);
        if (releaseError is not null)
        {
            return Result.Failure<RunCreateOutcome>(releaseError);
        }

        // (5e) every pinned script must name this project's approved revision with exactly that hash, checked before
        // the first write so a refused pin leaves no run, pin, pending row or usage.
        if (scriptPins.Count > 0)
        {
            var fault = await runPins.FindFaultAsync(command.ProjectId, scriptPins, cancellationToken).ConfigureAwait(false);
            if (fault is not null)
            {
                return BodyInvalid(
                    "a pinned script revision is not approved with that content hash",
                    [new ErrorDetail($"/script_revisions/{fault.Index}", fault.Reason)]);
            }
        }

        // (6) the writes, all inside the one C2 tenant transaction.
        var runId = Guid.CreateVersion7();

        // The run pins the capture options the project has now: the document is built after the run id exists and
        // validated before the first write, so invalid options refuse the create with no row. A changed option set
        // reaches only later runs; the stored document stays the one this create answered with (and a replay's).
        var captureOptions = await captureOptionsReader.GetAsync(orgId, command.ProjectId, cancellationToken)
            .ConfigureAwait(false);
        var builtCaptureConfig = RunCaptureConfig.Build(runId, command.ProjectId, captureOptions, schemas.Value);
        if (!builtCaptureConfig.IsSuccess)
        {
            return Result.Failure<RunCreateOutcome>(builtCaptureConfig.Error!);
        }

        var captureConfig = builtCaptureConfig.Value;

        var run = new NewRun(
            runId,
            orgId,
            command.ProjectId,
            manifestId,
            activePolicy?.PolicyRevisionId,
            manifest.SuiteRevisionId,
            environmentRevisionId,
            components?.GetRawText() ?? "{}",
            collectionTimeout,
            lateWindowMinutes,
            identity,
            captureConfig,
            Origin: origin);

        async ValueTask<Result<IReadOnlyList<int>>> WriteExecutionsAsync(CancellationToken token)
        {
            try
            {
                await db.ExecuteAsync(
                    OrchestratorSql.InsertPlannedExecutions,
                    new { org_id = orgId, run_id = runId, rows = set.RowsJson },
                    token).ConfigureAwait(false);
            }
            catch (PostgresException exception) when (
                exception.SqlState == PostgresErrorCodes.UniqueViolation
                && exception.ConstraintName == ExecutionKeyConstraint)
            {
                // The in-memory check above is the cheap path. With a fresh run id per create this cannot fire
                // today; it stays as defence in depth should run ids ever be reused, and a test pins the 422 mapping.
                return Result.Failure<IReadOnlyList<int>>(OrchestratorErrors.ExecutionKeyConflict(
                    [new ErrorDetail("/planned_executions", ApiErrorCode.ExecutionKeyConflict)]));
            }

            return Result.Success<IReadOnlyList<int>>(Enumerable.Range(1, set.ShardCount).ToArray());
        }

        // The binding writes its own audit row and outbox event, in this transaction: a run create that pinned a
        // release changed the same rows an explicit bind would, so the chain must say so either way. A replayed
        // Idempotency-Key never reaches here (the idempotency stage answers the stored response).
        async ValueTask AfterSlotsAsync(CancellationToken token)
        {
            if (scriptPins.Count > 0)
            {
                await runPins.PinAsync(command.ProjectId, runId, scriptPins, token).ConfigureAwait(false);
            }

            if (bindReleaseId is { } boundReleaseId)
            {
                await RunReleaseBinding.BindAsync(
                    boundReleaseId,
                    command.ProjectId,
                    runId,
                    orgId,
                    components,
                    db,
                    outbox,
                    audit,
                    AuditActorResolver.From(principals.Current),
                    token).ConfigureAwait(false);
            }
        }

        var written = await writer
            .WriteAsync(run, WriteExecutionsAsync, AfterSlotsAsync, cancellationToken)
            .ConfigureAwait(false);
        if (!written.IsSuccess)
        {
            return Result.Failure<RunCreateOutcome>(written.Error!);
        }

        activity?.SetTag("evidgate.run_id", runId.ToString("D"));
        if (identity.RefKind is { } refKind)
        {
            // ref_kind only: ref_name (which can carry a person's name) and the shas are never logged or tagged
            // (05.2.2 §8 — the tag is bounded to three values, the values themselves are high-cardinality).
            activity?.SetTag("evidgate.run.ref_kind", refKind);
        }

        return Result.Success(new RunCreateOutcome(runId, "queued", identity.UnverifiedRef, captureConfig), 201);
    }

    private static Result<RunCreateOutcome> ManifestInvalid(IReadOnlyList<ErrorDetail> details) =>
        Result.Failure<RunCreateOutcome>(
            OrchestratorErrors.ManifestInvalid("the manifest cannot be used to create a run", details));

    /// <summary>The manifest row the handler derives from (Dapper maps the snake_case columns).</summary>
    private sealed class ManifestRow
    {
        public Guid SuiteRevisionId { get; set; }

        public Guid? EnvironmentRevisionId { get; set; }

        public string Document { get; set; } = string.Empty;
    }

    /// <summary>Whether the manifest's suite and environment revisions resolve in the project.</summary>
    private sealed class RevisionRow
    {
        public bool SuiteKnown { get; set; }

        public bool EnvironmentKnown { get; set; }
    }
}
