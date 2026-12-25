using System.Text.Json;
using Evidgate.BuildingBlocks.Canonicalization;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Orchestrator.Application.Manifests;
using Evidgate.Modules.Orchestrator.Application.Releases;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Domain;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

namespace Evidgate.Modules.Orchestrator.Application.JobSpecs;

/// <summary>
/// <see cref="IJobSpecWriter"/> over the caller's tenant transaction: validates the document against
/// <c>jobspec.v1</c>, refuses secret-shaped values and mismatches with the run, and stores the canonical text once
/// per organization and hash in exactly three statements. It never opens a connection or a transaction, never logs
/// and never echoes a document value.
/// </summary>
/// <param name="db">The Dapper path over the ambient scope; it demands an active scope before it touches the database.</param>
/// <param name="scopes">The tenant-scope accessor; <c>Require()</c> is the guard that throws before any statement.</param>
/// <param name="schemas">The contract schema set, compiled on first use.</param>
internal sealed class JobSpecWriter(ITenantDb db, ITenantScopeAccessor scopes, Lazy<ContractSchemaSet> schemas) : IJobSpecWriter
{
    /// <inheritdoc />
    public async ValueTask<Result<string>> WriteAsync(Guid runId, JobSpec spec, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(spec);

        // The tenant-scope guard runs before any statement; local refusals below send nothing either way.
        var scope = scopes.Require();

        var canonical = CheckDocument(runId, spec);
        if (canonical.Refusal is { } refusal)
        {
            return Result.Failure<string>(refusal);
        }

        // Statement 1: the run and its pinned environment revision. An unknown run and another tenant's run answer
        // the same NotFound.
        var row = await db.QuerySingleOrDefaultAsync<PinnedRunRow>(
            JobSpecSql.ReadRun,
            new { org_id = scope.OrgId, run_id = runId },
            cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return Result.Failure<string>(OrchestratorErrors.RunNotFound);
        }

        var runFacts = new JobSpecRunFacts(
            row.SuiteRevisionId,
            row.EnvironmentRevisionId,
            JsonSerializer.Deserialize<string[]>(row.SecretRefs) ?? [],
            row.TestCommit,
            ReleaseMatch.ParseRunComponents(row.Components));
        var pinnedDetails = JobSpecRules.PinnedDetails(spec, runFacts);
        if (pinnedDetails.Count > 0)
        {
            return Result.Failure<string>(JobSpecRules.Invalid(pinnedDetails));
        }

        return await StoreAsync(scope.OrgId, runId, canonical.Utf8, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Stores the document of a hosted run. The server builds every member from the rows of the same transaction, so
    /// only the schema and the run's namespace are checked; there is no caller-supplied document to compare.
    /// </summary>
    internal async ValueTask<Result<string>> WriteHostedAsync(
        Guid runId,
        HostedJobSpec spec,
        CancellationToken cancellationToken)
    {
        var scope = scopes.Require();
        var utf8 = JobSpecCodec.Canonicalize(spec);
        var verdict = schemas.Value.Validate(JobSpecCodec.HostedSchemaKey, utf8);
        if (!verdict.IsValid)
        {
            return Result.Failure<string>(JobSpecRules.Invalid(JobSpecRules.SchemaDetails(verdict)));
        }

        if (JobSpecRules.NamespaceDetails(runId, spec.RunNamespace) is { } namespaceDetail)
        {
            return Result.Failure<string>(JobSpecRules.Invalid([namespaceDetail]));
        }

        return await StoreAsync(scope.OrgId, runId, utf8, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Statements 2 and 3: stores the text once under its hash and checks which run owns the stored row.</summary>
    private async ValueTask<Result<string>> StoreAsync(Guid orgId, Guid runId, byte[] utf8, CancellationToken cancellationToken)
    {
        var hash = JobSpecCodec.Hash(utf8);

        // Statement 2: the insert that writes nothing when the hash is already stored in this organization.
        await db.ExecuteAsync(
            JobSpecSql.Insert,
            new
            {
                id = Guid.CreateVersion7(),
                org_id = orgId,
                run_id = runId,
                job_spec_hash = hash,
                spec = JobSpecCodec.Text(utf8),
            },
            cancellationToken).ConfigureAwait(false);

        // Statement 3 always runs: the stored row's run tells a same-run replay from another run's document.
        var storedRunId = await db.QuerySingleOrDefaultAsync<Guid?>(
            JobSpecSql.SelectHash,
            new { org_id = orgId, job_spec_hash = hash },
            cancellationToken).ConfigureAwait(false);
        if (storedRunId is null)
        {
            throw new InvalidOperationException("job_spec row is missing right after the insert or conflict of its hash");
        }

        return storedRunId.Value == runId
            ? Result.Success(hash)
            : Result.Failure<string>(JobSpecRules.RunConflict);
    }

    /// <summary>Every check that needs no statement: canonical form, schema, secret shapes and the run's namespace.</summary>
    private (byte[] Utf8, Error? Refusal) CheckDocument(Guid runId, JobSpec spec)
    {
        var canonical = Canonicalize(spec);
        if (canonical.Refusal is not null)
        {
            return canonical;
        }

        var verdict = schemas.Value.Validate(JobSpecCodec.SchemaKey, canonical.Utf8);
        if (!verdict.IsValid)
        {
            return ([], JobSpecRules.Invalid(JobSpecRules.SchemaDetails(verdict)));
        }

        var details = new List<ErrorDetail>(JobSpecRules.SecretDetails(spec));
        if (JobSpecRules.NamespaceDetails(runId, spec.RunNamespace) is { } namespaceDetail)
        {
            details.Add(namespaceDetail);
        }

        return details.Count > 0 ? ([], JobSpecRules.Invalid(details)) : canonical;
    }

    /// <summary>The canonical UTF-8 bytes, or the 422 a record that cannot be serialised or canonicalised gets.</summary>
    private static (byte[] Utf8, Error? Refusal) Canonicalize(JobSpec spec)
    {
        try
        {
            return (JobSpecCodec.Canonicalize(spec), null);
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException or JsonCanonicalizationException or ArgumentException)
        {
            // The reason is closed and the path empty: no value of the record may travel in the error.
            return ([], JobSpecRules.Invalid([JobSpecRules.SerialisationFailure]));
        }
    }

    /// <summary>The columns statement 1 returns.</summary>
    /// <param name="SuiteRevisionId">The run's pinned suite revision.</param>
    /// <param name="EnvironmentRevisionId">The run's pinned environment revision.</param>
    /// <param name="SecretRefs">The environment revision's declared references as a JSON array text.</param>
    /// <param name="TestCommit">The run's pinned test commit, or null.</param>
    /// <param name="Components">The run's component digests as JSON object text.</param>
    private sealed record PinnedRunRow(
        Guid SuiteRevisionId,
        Guid EnvironmentRevisionId,
        string SecretRefs,
        string? TestCommit,
        string? Components);
}
