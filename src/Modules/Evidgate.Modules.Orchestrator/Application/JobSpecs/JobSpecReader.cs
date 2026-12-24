using System.Text.Json;
using Evidgate.BuildingBlocks.Canonicalization;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Domain;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

namespace Evidgate.Modules.Orchestrator.Application.JobSpecs;

/// <summary>
/// <see cref="IJobSpecReader"/> over the caller's tenant transaction in exactly one statement. A malformed or unknown
/// hash answers <c>not_found</c>; a stored document that no longer hashes to its key, deserialises strictly or names
/// its row's run fails closed with <c>job_spec_corrupt</c> (500). It never logs and never echoes a stored value.
/// </summary>
/// <param name="db">The Dapper path over the ambient scope; it demands an active scope before it touches the database.</param>
/// <param name="scopes">The tenant-scope accessor; <c>Require()</c> is the guard that throws before any statement.</param>
internal sealed class JobSpecReader(ITenantDb db, ITenantScopeAccessor scopes) : IJobSpecReader
{
    /// <inheritdoc />
    public async ValueTask<Result<StoredJobSpec>> ReadAsync(string jobSpecHash, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(jobSpecHash);

        var scope = scopes.Require();

        // A hash outside the sha256 shape names no row; it gets the same NotFound as a well-formed absent one.
        if (!DigestShape.IsSha256(jobSpecHash))
        {
            return Result.Failure<StoredJobSpec>(JobSpecRules.SpecNotFound);
        }

        var row = await db.QuerySingleOrDefaultAsync<StoredRow>(
            JobSpecSql.SelectStored,
            new { org_id = scope.OrgId, job_spec_hash = jobSpecHash },
            cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return Result.Failure<StoredJobSpec>(JobSpecRules.SpecNotFound);
        }

        return Verify(row, jobSpecHash);
    }

    /// <summary>Recomputes the canonical hash and the namespace of the stored document; any disagreement is corrupt.</summary>
    private static Result<StoredJobSpec> Verify(StoredRow row, string jobSpecHash)
    {
        byte[] canonical;
        try
        {
            canonical = JobSpecCodec.Canonicalize(row.Spec);
        }
        catch (Exception exception) when (exception is JsonException or JsonCanonicalizationException or ArgumentException)
        {
            return Result.Failure<StoredJobSpec>(JobSpecRules.Corrupt);
        }

        if (!string.Equals(JobSpecCodec.Hash(canonical), jobSpecHash, StringComparison.Ordinal))
        {
            return Result.Failure<StoredJobSpec>(JobSpecRules.Corrupt);
        }

        var spec = JobSpecCodec.Deserialize(canonical);
        if (spec is null || !string.Equals(spec.RunNamespace, JobSpec.NamespaceOf(row.RunId), StringComparison.Ordinal))
        {
            return Result.Failure<StoredJobSpec>(JobSpecRules.Corrupt);
        }

        return Result.Success(new StoredJobSpec(jobSpecHash, row.RunId, spec));
    }

    /// <summary>The columns the reader's one statement returns.</summary>
    /// <param name="RunId">The run the row was written for.</param>
    /// <param name="Spec">The stored JSON document text.</param>
    private sealed record StoredRow(Guid RunId, string Spec);
}
