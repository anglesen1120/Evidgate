using Npgsql;

namespace Isolation.Tests.Api;

/// <summary>
/// Makes a seeded organization data-equivalent to a workspace a person made by signing up: the sign-up record, both
/// accepted documents and the free plan assigned without a support grant. Owner SQL, because no route of this host can
/// reach a provider sign-in. The plan's ceilings are far above anything the probes use, so the org's own controls
/// answer as they would without a plan.
/// </summary>
internal static class SelfMadeWorkspaceSeed
{
    private const long Ceiling = 1_000_000_000_000;

    internal static async Task SeedAsync(string ownerConnectionString, Guid org, Guid founder, CancellationToken token)
    {
        await using var connection = new NpgsqlConnection(ownerConnectionString);
        await connection.OpenAsync(token).ConfigureAwait(false);
        await using var insert = new NpgsqlCommand(
            """
            insert into public.self_signup (id, org_id, user_id) values (pg_catalog.uuidv7(), @org, @user);
            insert into public.legal_acceptance (id, org_id, user_id, document, version, sha256, language)
            select pg_catalog.uuidv7(), @org, @user, document, '2026-01', pg_catalog.repeat('a', 64), 'vi'
              from pg_catalog.unnest(array['terms', 'privacy']) as document;
            insert into public.usage_plan_revision
                (id, code, seq, label, results_limit, ai_credit_limit_micro, actor_id)
            values (@revision, 'isolation-free', 1, 'Isolation free', @ceiling, @ceiling, pg_catalog.uuidv7());
            insert into public.usage_plan_assignment
                (id, org_id, seq, plan_revision_id, results_limit, ai_credit_limit_micro, request_key, request_hash, source)
            values (pg_catalog.uuidv7(), @org, 1, @revision, @ceiling, @ceiling, 'self_sign_up',
                    pg_catalog.sha256(pg_catalog.convert_to('self_sign_up:isolation-free', 'UTF8')), 'sign_up')
            """,
            connection);
        insert.Parameters.AddWithValue("org", org);
        insert.Parameters.AddWithValue("user", founder);
        insert.Parameters.AddWithValue("revision", Guid.CreateVersion7());
        insert.Parameters.AddWithValue("ceiling", Ceiling);
        await insert.ExecuteNonQueryAsync(token).ConfigureAwait(false);
    }
}
