using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Catalog.Contracts;
using Evidgate.Modules.Evidence.Contracts;
using Evidgate.Modules.Ingestion.Contracts;
using Evidgate.Modules.Orchestrator.Application.Manifests;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;
using Evidgate.Modules.Policy.Contracts;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Evidgate.Modules.Orchestrator.Application.Runs;

/// <summary>What a new run pins from its manifest and the project's active policy, read before the first write.</summary>
internal sealed record PreparedRun(
    Guid SuiteRevisionId,
    Guid EnvironmentRevisionId,
    PlannedSet Planned,
    Guid? PolicyRevisionId,
    TimeSpan CollectionTimeout,
    int LateWindowMinutes);

/// <summary>
/// The pins every way of creating a run from a manifest takes the same way, so an ordinary run and a hosted run
/// cannot drift in what they accept. Every call runs on the caller's tenant transaction.
/// </summary>
internal sealed class RunPreparation(
    ITenantDb db,
    ICatalogContracts catalog,
    IPolicyContracts policies,
    ICaptureOptionsReader captureOptionsReader,
    Lazy<ContractSchemaSet> schemas,
    IOptions<RunsOptions> options,
    IOptions<IngestionLimits> ingestionLimits)
{
    /// <summary>The planned_execution unique constraint a 23505 on the execution key names (migration 0031).</summary>
    internal const string ExecutionKeyConstraint = "planned_execution_run_execution_key";

    /// <summary>
    /// The manifest of this project (another tenant's is invisible, so unknown and foreign are one 404), its suite
    /// and environment revisions resolved, its planned executions derived and the active policy read.
    /// </summary>
    internal async ValueTask<Result<PreparedRun>> FromManifestAsync(
        Guid orgId,
        Guid projectId,
        Guid manifestId,
        CancellationToken cancellationToken)
    {
        var manifest = await db.QuerySingleOrDefaultAsync<ManifestRow>(
            OrchestratorSql.RunManifest,
            new { org_id = orgId, project_id = projectId, manifest_id = manifestId },
            cancellationToken).ConfigureAwait(false);
        if (manifest is null)
        {
            return Result.Failure<PreparedRun>(OrchestratorErrors.ManifestNotFound);
        }

        if (manifest.EnvironmentRevisionId is not { } environmentRevisionId)
        {
            // run.environment_revision_id is NOT NULL, so a manifest with no environment cannot create a run.
            return ManifestInvalid("/environment_revision_id", CreateRunCommandHandler.UnknownEnvironmentRevision);
        }

        var checkedRevisions = await CheckRevisionsAsync(
            orgId, projectId, manifest.SuiteRevisionId, environmentRevisionId, cancellationToken).ConfigureAwait(false);
        if (!checkedRevisions.IsSuccess)
        {
            return Result.Failure<PreparedRun>(checkedRevisions.Error!);
        }

        var (planned, refusal) = await RunPlanDeriver.DeriveAsync(
            catalog, projectId, manifest.Document, ingestionLimits.Value, cancellationToken).ConfigureAwait(false);
        if (refusal is not null)
        {
            return Result.Failure<PreparedRun>(refusal);
        }

        // One lock-free read inside this transaction: no project row lock, so a run create never holds the row a
        // concurrent activation locks, and the pin is the revision active when this transaction commits.
        var activePolicy = await policies.GetActivePolicyAsync(projectId, cancellationToken).ConfigureAwait(false);

        return Result.Success(new PreparedRun(
            manifest.SuiteRevisionId,
            environmentRevisionId,
            planned!,
            activePolicy?.PolicyRevisionId,
            activePolicy?.CollectionTimeoutMinutes is { } timeout
                ? TimeSpan.FromMinutes(timeout)
                : options.Value.DefaultCollectionTimeout,
            activePolicy?.LateWindowMinutes ?? options.Value.DefaultLateWindowMinutes));
    }

    /// <summary>
    /// The capture options the project has now, built into the run's document and validated before the first write,
    /// so invalid options refuse the create with no row and a later change reaches only later runs.
    /// </summary>
    internal async ValueTask<Result<string>> CaptureConfigAsync(
        Guid orgId,
        Guid projectId,
        Guid runId,
        CancellationToken cancellationToken)
    {
        var captureOptions = await captureOptionsReader.GetAsync(orgId, projectId, cancellationToken)
            .ConfigureAwait(false);
        return RunCaptureConfig.Build(runId, projectId, captureOptions, schemas.Value);
    }

    /// <summary>Writes the planned executions and answers the 1-based shard indexes to open.</summary>
    internal async ValueTask<Result<IReadOnlyList<int>>> WritePlannedExecutionsAsync(
        Guid orgId,
        Guid runId,
        PlannedSet planned,
        CancellationToken cancellationToken)
    {
        try
        {
            await db.ExecuteAsync(
                OrchestratorSql.InsertPlannedExecutions,
                new { org_id = orgId, run_id = runId, rows = planned.RowsJson },
                cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException exception) when (
            exception.SqlState == PostgresErrorCodes.UniqueViolation
            && exception.ConstraintName == ExecutionKeyConstraint)
        {
            // The in-memory check of the derivation is the cheap path. With a fresh run id per create this cannot
            // fire; it stays as defence in depth should run ids ever be reused, and a test pins the 422 mapping.
            return Result.Failure<IReadOnlyList<int>>(OrchestratorErrors.ExecutionKeyConflict(
                [new ErrorDetail("/planned_executions", ApiErrorCode.ExecutionKeyConflict)]));
        }

        return Result.Success<IReadOnlyList<int>>(Enumerable.Range(1, planned.ShardCount).ToArray());
    }

    /// <summary>Both revisions the manifest pins must be ones of this project.</summary>
    private async ValueTask<Result> CheckRevisionsAsync(
        Guid orgId,
        Guid projectId,
        Guid suiteRevisionId,
        Guid environmentRevisionId,
        CancellationToken cancellationToken)
    {
        var revisions = await db.QuerySingleOrDefaultAsync<RevisionRow>(
            OrchestratorSql.RunRevisionTargets,
            new
            {
                org_id = orgId,
                project_id = projectId,
                suite_revision_id = suiteRevisionId,
                environment_revision_id = environmentRevisionId,
            },
            cancellationToken).ConfigureAwait(false);
        if (revisions is null || !revisions.SuiteKnown)
        {
            return Result.Failure(ManifestInvalid("/suite_revision_id", CreateRunCommandHandler.UnknownSuiteRevision).Error!);
        }

        return revisions.EnvironmentKnown
            ? Result.Success()
            : Result.Failure(ManifestInvalid("/environment_revision_id", CreateRunCommandHandler.UnknownEnvironmentRevision).Error!);
    }

    private static Result<PreparedRun> ManifestInvalid(string path, string reason) =>
        Result.Failure<PreparedRun>(OrchestratorErrors.ManifestInvalid(
            "the manifest cannot be used to create a run", [new ErrorDetail(path, reason)]));

    /// <summary>The manifest row (Dapper maps the snake_case columns).</summary>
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
