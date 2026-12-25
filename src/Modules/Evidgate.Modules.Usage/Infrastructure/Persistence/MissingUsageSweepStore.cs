using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Ingestion.Contracts;

namespace Evidgate.Modules.Usage.Infrastructure.Persistence;

/// <summary>
/// The missing-usage repair's statements over this module's own tables, on the ambient tenant transaction. Row security
/// bounds every read to the tenant; the org predicate is what the indexes lead with.
/// </summary>
internal sealed class MissingUsageSweepStore(ITenantDb db)
{
    private const int LockNamespace = 7424;

    private const string LockSql = "select pg_advisory_xact_lock(@namespace, hashtext(@org_id::text))";

    private const string ReadCursorSql = """
        select through_created_at as "CreatedAt", through_batch_id as "Id"
        from public.usage_sweep_cursor
        where org_id = @org_id
        """;

    private const string SaveCursorSql = """
        insert into public.usage_sweep_cursor (id, org_id, through_created_at, through_batch_id)
        values (@id, @org_id, @created_at, @batch_id)
        on conflict (org_id) do update
          set through_created_at = excluded.through_created_at, through_batch_id = excluded.through_batch_id
        """;

    // One lookup per key: without statistics, a plain "any(keys)" reads every ledger row of the organization.
    internal const string BilledKeysSql = """
        select wanted.billing_key
        from unnest(@billing_keys::text[]) as wanted(billing_key)
        cross join lateral (
          select 1 from public.usage_ledger_entry
          where org_id = @org_id and billing_key = wanted.billing_key
          limit 1
        ) as billed
        """;

    // The very lock the ledger's insert guard takes for the month, so a statement cannot be issued between this
    // question and the insert that follows it.
    private const string LockPeriodSql =
        "select pg_advisory_xact_lock_shared(hashtextextended(@org_id::text || ':' || @period, 0))";

    private const string PeriodIssuedSql = """
        select exists (select 1 from public.billing_statement where org_id = @org_id and period = @period)
        """;

    /// <summary>Holds the organization's repair to one transaction at a time until commit.</summary>
    public Task LockAsync(Guid orgId, CancellationToken cancellationToken) =>
        db.ExecuteAsync(LockSql, new { @namespace = LockNamespace, org_id = orgId }, cancellationToken);

    /// <summary>The last batch examined, or null when the organization was never swept.</summary>
    public Task<AcceptedBatchCursor?> ReadCursorAsync(Guid orgId, CancellationToken cancellationToken) =>
        db.QuerySingleOrDefaultAsync<AcceptedBatchCursor>(ReadCursorSql, new { org_id = orgId }, cancellationToken);

    /// <summary>Moves the organization's position; the database refuses a backward move.</summary>
    public Task SaveCursorAsync(Guid orgId, AcceptedBatchCursor through, CancellationToken cancellationToken) =>
        db.ExecuteAsync(
            SaveCursorSql,
            new { id = Guid.CreateVersion7(), org_id = orgId, created_at = through.CreatedAt, batch_id = through.Id },
            cancellationToken);

    /// <summary>Which of one page's billing keys the ledger already holds, in one read.</summary>
    public async Task<HashSet<string>> ReadBilledKeysAsync(
        Guid orgId,
        string[] billingKeys,
        CancellationToken cancellationToken)
    {
        var billed = await db
            .QueryAsync<string>(
                BilledKeysSql,
                new { org_id = orgId, billing_keys = new TextArrayParameter(billingKeys) },
                cancellationToken)
            .ConfigureAwait(false);

        return billed.ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Whether the month has an issued statement; holds it that way until commit when it has none.</summary>
    public async Task<bool> IsPeriodIssuedAsync(Guid orgId, string period, CancellationToken cancellationToken)
    {
        var parameters = new { org_id = orgId, period };
        await db.ExecuteAsync(LockPeriodSql, parameters, cancellationToken).ConfigureAwait(false);

        return await db.ScalarAsync<bool>(PeriodIssuedSql, parameters, cancellationToken).ConfigureAwait(false);
    }
}
