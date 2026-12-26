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
        var read = await ReadCanonicalAsync(jobSpecHash, cancellationToken).ConfigureAwait(false);
        if (!read.IsSuccess)
        {
            return Result.Failure<StoredJobSpec>(read.Error!);
        }

        var spec = JobSpecCodec.Deserialize(read.Value.Utf8);
        return spec is null || !InRun(spec.RunNamespace, read.Value.RunId)
            ? Result.Failure<StoredJobSpec>(JobSpecRules.Corrupt)
            : Result.Success(new StoredJobSpec(jobSpecHash, read.Value.RunId, spec));
    }

    /// <summary>A hosted run's document, verified the same way; a document of another version is corrupt here.</summary>
    internal async ValueTask<Result<StoredHostedJobSpec>> ReadHostedAsync(
        string jobSpecHash,
        CancellationToken cancellationToken)
    {
        var read = await ReadCanonicalAsync(jobSpecHash, cancellationToken).ConfigureAwait(false);
        if (!read.IsSuccess)
        {
            return Result.Failure<StoredHostedJobSpec>(read.Error!);
        }

        var spec = JobSpecCodec.Read<HostedJobSpec>(read.Value.Utf8);
        return spec is not { SchemaVersion: HostedJobSpec.Version, Source.Kind: HostedJobSpec.ScriptRevisionSource }
            || !InRun(spec.RunNamespace, read.Value.RunId)
                ? Result.Failure<StoredHostedJobSpec>(JobSpecRules.Corrupt)
                : Result.Success(new StoredHostedJobSpec(read.Value.RunId, read.Value.Utf8, spec));
    }

    private static bool InRun(string runNamespace, Guid runId) =>
        string.Equals(runNamespace, JobSpec.NamespaceOf(runId), StringComparison.Ordinal);

    /// <summary>The stored document's canonical bytes; a text that no longer hashes to its key is corrupt.</summary>
    private async ValueTask<Result<CanonicalRow>> ReadCanonicalAsync(
        string jobSpecHash,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(jobSpecHash);

        var scope = scopes.Require();

        // A hash outside the sha256 shape names no row; it gets the same NotFound as a well-formed absent one.
        if (!DigestShape.IsSha256(jobSpecHash))
        {
            return Result.Failure<CanonicalRow>(JobSpecRules.SpecNotFound);
        }

        var row = await db.QuerySingleOrDefaultAsync<StoredRow>(
            JobSpecSql.SelectStored,
            new { org_id = scope.OrgId, job_spec_hash = jobSpecHash },
            cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return Result.Failure<CanonicalRow>(JobSpecRules.SpecNotFound);
        }

        byte[] canonical;
        try
        {
            canonical = JobSpecCodec.Canonicalize(row.Spec);
        }
        catch (Exception exception) when (exception is JsonException or JsonCanonicalizationException or ArgumentException)
        {
            return Result.Failure<CanonicalRow>(JobSpecRules.Corrupt);
        }

        return string.Equals(JobSpecCodec.Hash(canonical), jobSpecHash, StringComparison.Ordinal)
            ? Result.Success(new CanonicalRow(row.RunId, canonical))
            : Result.Failure<CanonicalRow>(JobSpecRules.Corrupt);
    }

    /// <summary>The columns the reader's one statement returns.</summary>
    /// <param name="RunId">The run the row was written for.</param>
    /// <param name="Spec">The stored JSON document text.</param>
    private sealed record StoredRow(Guid RunId, string Spec);

    private sealed record CanonicalRow(Guid RunId, byte[] Utf8);
}

/// <summary>A verified hosted job document: the run it was written for, its canonical bytes and their reading.</summary>
internal sealed record StoredHostedJobSpec(Guid RunId, byte[] Utf8, HostedJobSpec Spec);
