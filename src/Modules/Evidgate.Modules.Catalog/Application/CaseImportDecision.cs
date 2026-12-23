using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Catalog.Contracts;
using Evidgate.Modules.Catalog.Infrastructure.Persistence;
using Npgsql;

namespace Evidgate.Modules.Catalog.Application;

/// <summary>One row of <c>public.case_import_identity</c> as the handlers read it.</summary>
internal sealed record CaseImportRow
{
    public Guid Id { get; init; }

    public Guid ProjectId { get; init; }

    public string ProducerId { get; init; } = string.Empty;

    public string SuiteKey { get; init; } = string.Empty;

    public string DisplayName { get; init; } = string.Empty;

    public string NameHash { get; init; } = string.Empty;

    public Guid? CaseId { get; init; }

    public Guid? ProposedCaseId { get; init; }

    public string State { get; init; } = string.Empty;

    public Guid? FirstSeenRunId { get; init; }

    public DateTimeOffset? ResolvedAt { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public int Version { get; init; }

    /// <summary>True once a person decided: bound to a case, or dismissed.</summary>
    public bool Decided => State == CaseImportDecision.Mapped;

    public CaseImportMappingDto ToDto() => new(
        Id,
        ProjectId,
        ProducerId,
        SuiteKey,
        DisplayName,
        State,
        CaseId,
        ProposedCaseId,
        Dismissed: Decided && CaseId is null,
        FirstSeenRunId,
        ResolvedAt,
        CreatedAt);
}

/// <summary>What a decision did: the row as it now stands, or why it was refused.</summary>
internal readonly record struct CaseImportOutcome(CaseImportRow? Row, bool Changed, Error? Error);

/// <summary>
/// The two decisions on a locked identity row. Neither touches evidence, a revision or a release decision: a binding adds
/// the mapping row's case and one provenance row.
/// </summary>
internal static class CaseImportDecision
{
    internal const string Mapped = "mapped";

    private const string CaseKeyIndex = "case_import_identity_case_key";

    internal static Error NotFound => Error.NotFound("no case import mapping with that id is visible to this tenant");

    private static Error AlreadyDecided => Error.Conflict(
        ApiErrorCode.MappingConflict,
        "the identity is already mapped, or the case already stands for another identity");

    /// <summary>Binds the row to <paramref name="caseId"/>; a repeat of the same binding changes nothing.</summary>
    internal static async ValueTask<CaseImportOutcome> BindAsync(
        ITenantDb db,
        CaseImportRow row,
        Guid caseId,
        Guid? resolvedBy,
        CancellationToken cancellationToken)
    {
        if (row.CaseId is { } bound)
        {
            return bound == caseId
                ? new CaseImportOutcome(row, false, null)
                : new CaseImportOutcome(null, false, AlreadyDecided);
        }

        var commit = await db.ScalarAsync<string?>(
            CaseImportSql.BindableCase,
            new { case_id = caseId, project_id = row.ProjectId },
            cancellationToken).ConfigureAwait(false);
        if (commit is null)
        {
            return new CaseImportOutcome(null, false, Error.Invalid(
                "no live catalog test case with that id is visible in this project",
                [new ErrorDetail("/case_id", "case_not_found")]));
        }

        var decided = await DecideAsync(db, row, caseId, resolvedBy, cancellationToken).ConfigureAwait(false);
        if (decided.Error is null)
        {
            // The raw key is the mapping's own identity, so the untrusted name is not copied into a second table.
            await db.ExecuteAsync(
                CaseImportSql.InsertProvenance,
                new { id = Guid.CreateVersion7(), case_id = caseId, raw_key = $"{row.ProducerId}:{row.NameHash}", commit_sha = commit },
                cancellationToken).ConfigureAwait(false);
        }

        return decided;
    }

    /// <summary>Records that the identity stands for no case, so later reports do not surface it again.</summary>
    internal static async ValueTask<CaseImportOutcome> DismissAsync(
        ITenantDb db,
        CaseImportRow row,
        Guid? resolvedBy,
        CancellationToken cancellationToken)
    {
        if (row.Decided)
        {
            return row.CaseId is null
                ? new CaseImportOutcome(row, false, null)
                : new CaseImportOutcome(null, false, AlreadyDecided);
        }

        return await DecideAsync(db, row, null, resolvedBy, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Names the audited object; a repeat that changed nothing leaves no audit row. No reported text goes in.</summary>
    internal static void Record(IAuditTrail audit, Guid mappingId, bool changed)
    {
        if (!changed)
        {
            audit.Suppress();
            return;
        }

        audit.Describe(new AuditObject("case_import_identity", mappingId.ToString("D")));
    }

    private static async ValueTask<CaseImportOutcome> DecideAsync(
        ITenantDb db,
        CaseImportRow row,
        Guid? caseId,
        Guid? resolvedBy,
        CancellationToken cancellationToken)
    {
        int updated;
        try
        {
            updated = await db.ExecuteAsync(
                CaseImportSql.Decide,
                new { id = row.Id, version = row.Version, case_id = caseId, resolved_by = resolvedBy },
                cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation && exception.ConstraintName == CaseKeyIndex)
        {
            return new CaseImportOutcome(null, false, AlreadyDecided);
        }

        if (updated == 0)
        {
            return new CaseImportOutcome(null, false, AlreadyDecided);
        }

        var stored = await db.QuerySingleOrDefaultAsync<CaseImportRow>(CaseImportSql.LockById, new { id = row.Id }, cancellationToken)
            .ConfigureAwait(false);
        return new CaseImportOutcome(stored, true, null);
    }
}
