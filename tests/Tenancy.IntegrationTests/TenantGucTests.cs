using Evidgate.BuildingBlocks.Persistence.Isolation;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// AC3 / FR-02-11 / 00 §5.4.7 (TL T2): a tenant table read with no tenant context
/// returns zero rows — never an error and never every row. The helper returns NULL
/// for both the unset and the empty setting, which is what makes a missing
/// <c>set_config</c> a fail-closed read instead of an open one, and the seeded rows
/// are proven visible under a set tenant so the zero cannot come from an empty table.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class TenantGucTests
{
    private readonly PostgresTenancyFixture _fixture;

    public TenantGucTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task TenantGuc_Unset_OrEmpty_ReturnsZeroRows()
    {
        await using var dedicated = await _fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        var orgId = Guid.CreateVersion7();
        var projectId = Guid.CreateVersion7();

        await SeedAsync(database, orgId, projectId);

        // The tenant tables of this database: every public table that carries `org_id`
        // and that contracts/rls-exceptions.txt does NOT excuse. A `catalogue` table
        // keeps its built-in rows readable for every org by design (02 §4.5) and a
        // `mechanism` table has no policy at all (0006-0008), so neither is under the
        // fail-closed-zero-rows rule; `organization` is the T4 platform case and is
        // asserted separately at the end.
        var exceptions = RlsExceptionFile.Read();
        var tenantTables = await DiscoverOrgScopedTablesAsync(_fixture.AppConnectionString(database), exceptions);
        tenantTables.ShouldContain("public.project");
        tenantTables.ShouldContain("public.rls_probe");
        tenantTables.ShouldContain("public.idempotency_record");
        tenantTables.ShouldContain("public.draft");
        tenantTables.ShouldContain("public.support_grant");

        // What the migration owner sees with no tenant setting: the permissive
        // `TO evidgate_owner` policies (0003-0007) make this the whole table, so a
        // later zero on the app connection is a policy outcome, not an empty table.
        var ownerCounts = await CountAsync(_fixture.OwnerConnectionString(database), orgId: null, tenantTables);
        foreach (var table in tenantTables)
        {
            ownerCounts[table].ShouldBeGreaterThan(0, $"{table} is seeded, so the fail-closed zero below is meaningful");
        }

        // 1. Never set: every tenant table returns zero rows through evidgate_app.
        await AssertZeroRowsAsync(database, setEmptyValue: false, tenantTables);

        // 2. Set to the empty string: the same outcome through NULLIF(…, '')::uuid — a
        //    deployed setting that is present but blank must not open the scope.
        await AssertZeroRowsAsync(database, setEmptyValue: true, tenantTables);

        // 3. Set to the tenant: the seeded rows are exactly what becomes visible, so
        //    (1) and (2) are the policies' doing and the setting is what they read.
        var scopedCounts = await CountAsync(_fixture.AppConnectionString(database), orgId, tenantTables);
        foreach (var table in tenantTables)
        {
            scopedCounts[table].ShouldBe(ownerCounts[table], $"{table} is fully visible to its own tenant");
        }

        // 4. `organization` (T4): its policy compares the row's own `id`, so an unset or
        //    empty tenant hides every org row too — an org list is served by
        //    evidgate_resolve.member_orgs (02.6.1-T3), never by this select.
        await using (var unset = await TenantScope.BeginAsync(_fixture.AppConnectionString(database)))
        {
            (await unset.ScalarAsync<bool>("select evidgate.current_org_id() is null")).ShouldBeTrue();
            (await unset.ScalarAsync<long>("select count(*) from public.organization")).ShouldBe(0);
        }

        await using (var empty = await TenantScope.BeginAsync(_fixture.AppConnectionString(database)))
        {
            await empty.SetAsync("evidgate.org_id", string.Empty);
            (await empty.ScalarAsync<bool>("select evidgate.current_org_id() is null")).ShouldBeTrue();
            (await empty.ScalarAsync<long>("select count(*) from public.organization")).ShouldBe(0);
        }

        await using (var owner = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(database)))
        {
            (await owner.ScalarAsync<long>("select count(*) from public.organization")).ShouldBe(1);
        }
    }

    /// <summary>
    /// Reads every tenant table as <c>evidgate_app</c>, with the tenant setting never
    /// set or set to the empty string, asserting zero rows and that the helper answered
    /// NULL instead of raising.
    /// </summary>
    private async Task AssertZeroRowsAsync(
        string database,
        bool setEmptyValue,
        IReadOnlyList<string> tenantTables)
    {
        await using var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(database));

        if (setEmptyValue)
        {
            // The parameterised form of SET LOCAL (00 §5.4.2, 00 §5.7 S1).
            await scope.SetAsync("evidgate.org_id", string.Empty);
        }

        (await scope.ScalarAsync<bool>("select evidgate.current_org_id() is null"))
            .ShouldBeTrue("the helper returns NULL, never an error, when the setting is missing or empty");

        foreach (var table in tenantTables)
        {
            (await scope.ScalarAsync<long>($"select count(*) from {table}"))
                .ShouldBe(0, $"{table} must return zero rows without a tenant context");
        }
    }

    /// <summary>
    /// The org-scoped tables of one database, read as the application role: public
    /// tables that carry <c>org_id</c> and that the exception list does not excuse.
    /// </summary>
    private static async Task<IReadOnlyList<string>> DiscoverOrgScopedTablesAsync(
        string connectionString,
        RlsExceptionList exceptions)
    {
        const string sql = """
            select pg_catalog.format('%I.%I', n.nspname, c.relname)
              from pg_catalog.pg_class c
              join pg_catalog.pg_namespace n on n.oid = c.relnamespace
             where c.relkind in ('r', 'p')
               and n.nspname <> 'information_schema'
               and n.nspname not like 'pg\_%'
               and exists (select 1
                             from pg_catalog.pg_attribute a
                            where a.attrelid = c.oid
                              and a.attname = 'org_id'
                              and a.attnum > 0
                              and not a.attisdropped)
             order by 1
            """;

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;

        var names = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(TestContext.Current.CancellationToken).ConfigureAwait(false))
        {
            // `format('%I.%I', …)` re-emits catalog identifiers quoted, so the name is
            // safe to interpolate into a statement (the same rule as the harness census).
            names.Add(await reader.GetFieldValueAsync<string>(0, TestContext.Current.CancellationToken).ConfigureAwait(false));
        }

        return names.Where(name => exceptions.Find(name) is null).ToList();
    }

    /// <summary>Row counts per table for one role and one tenant setting.</summary>
    private static async Task<Dictionary<string, long>> CountAsync(
        string connectionString,
        Guid? orgId,
        IReadOnlyList<string> tables)
    {
        await using var scope = await TenantScope.BeginAsync(connectionString, orgId);

        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var table in tables)
        {
            counts[table] = await scope.ScalarAsync<long>($"select count(*) from {table}");
        }

        return counts;
    }

    private async Task SeedAsync(string database, Guid orgId, Guid projectId)
    {
        await using var scope = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(database));

        await scope.ExecuteAsync(
            "insert into public.organization (id, name, slug) values (@id, @name, @slug)",
            ("id", orgId),
            ("name", "Acme"),
            ("slug", "acme"));
        await scope.ExecuteAsync(
            "insert into public.project (id, org_id, name, slug) values (@id, @org_id, @name, @slug)",
            ("id", projectId),
            ("org_id", orgId),
            ("name", "Checkout"),
            ("slug", "checkout"));
        await scope.ExecuteAsync(
            "insert into public.rls_probe (org_id, id, label) values (@org_id, @id, @label)",
            ("org_id", orgId),
            ("id", Guid.CreateVersion7()),
            ("label", "probe"));
        await scope.ExecuteAsync(
            """
            insert into public.idempotency_record
                (id, org_id, project_id, operation, key, request_hash, expires_at)
            values (@id, @org_id, @project_id, @operation, @key, @request_hash, now() + interval '25 hours')
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId),
            ("operation", "project:create"),
            ("key", "k-1"),
            ("request_hash", "sha256:0"));
        await scope.ExecuteAsync(
            """
            insert into public.audit_log (id, org_id, seq, actor_type, actor_id, action, prev_hash, entry_hash)
            values (@id, @org_id, 1, 'system', 'system', 'probe.seed', decode(repeat('00', 32), 'hex'), decode(repeat('01', 32), 'hex'))
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId));
        // One credit account and the grant entry that built its balance (migration 0135), owner-written like the rows above.
        var creditAccountId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            "insert into public.ai_credit_account (id, org_id, balance_micro) values (@id, @org_id, 0)",
            ("id", creditAccountId),
            ("org_id", orgId));
        await scope.ExecuteAsync(
            """
            insert into public.ai_credit_entry (id, org_id, account_id, kind, amount_micro, billing_key, payload_hash, actor)
            values (@id, @org_id, @account_id, 'grant', 1000, 'ai:grant:probe', @payload_hash, 'system')
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("account_id", creditAccountId),
            ("payload_hash", "sha256:" + new string('b', 64)));
        // The open reserve of one hold (migration 0147): the reserve entry's trigger writes the
        // ai_credit_open_reserve row, owner-seeded like the others so the fail-closed-zero read hides one.
        await scope.ExecuteAsync(
            """
            insert into public.ai_credit_entry
                (id, org_id, account_id, project_id, kind, amount_micro, call_id, billing_key, payload_hash, actor)
            values (@id, @org_id, @account_id, @project_id, 'reserve', 500, @call_id, 'ai:reserve:probe',
                    @payload_hash, 'system')
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("account_id", creditAccountId),
            ("project_id", projectId),
            ("call_id", Guid.CreateVersion7()),
            ("payload_hash", "sha256:" + new string('c', 64)));
        // A platform identity parent for the tracker consent below.
        var installer = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            "insert into public.\"user\" (id, email) values (@id, 'installer@example.test')",
            ("id", installer));
        // The tracker tables (migrations 0139 and 0143): one live connection, its sync row, one cached item and one
        // pending consent, written by the owner so the fail-closed-zero assertions below have a row of each to hide.
        // The consent names the account above because its FK requires one.
        var trackerConnectionId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.tracker_connection (id, org_id, project_id, provider, access_token_cipher)
            values (@id, @org_id, @project_id, 'jira_cloud', 'probe-cipher')
            """,
            ("id", trackerConnectionId),
            ("org_id", orgId),
            ("project_id", projectId));
        await scope.ExecuteAsync(
            """
            insert into public.tracker_sync (org_id, project_id, connection_id, selection, selection_hash, next_sync_at)
            values (@org_id, @project_id, @connection_id, '{"resource":"probe"}'::jsonb, @selection_hash, now() + interval '1 day')
            """,
            ("org_id", orgId),
            ("project_id", projectId),
            ("connection_id", trackerConnectionId),
            ("selection_hash", "sha256:" + new string('c', 64)));
        var trackerBugId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.tracker_item (id, org_id, project_id, connection_id, provider_id, provider_key, kind, content_hash)
            values (@id, @org_id, @project_id, @connection_id, '10001', 'PROBE-1', 'bug', @content_hash)
            """,
            ("id", trackerBugId),
            ("org_id", orgId),
            ("project_id", projectId),
            ("connection_id", trackerConnectionId),
            ("content_hash", "sha256:" + new string('a', 64)));
        await scope.ExecuteAsync(
            """
            insert into public.tracker_oauth_state (id, org_id, project_id, user_id, provider, state_hash, redirect_uri, expires_at)
            values (@id, @org_id, @project_id, @user_id, 'linear', @state_hash, 'https://app.example.test/callback', now() + interval '10 minutes')
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId),
            ("user_id", installer),
            ("state_hash", (byte[])[.. Guid.NewGuid().ToByteArray(), .. Guid.NewGuid().ToByteArray()]));
        await scope.ExecuteAsync(
            """
            insert into public.retention_policy (id, org_id, project_id, artifact_days, metadata_days)
            values (@id, @org_id, @project_id, 14, 90)
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId));
        var aiAuthor = Guid.CreateVersion7();
        var aiMembership = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            $"""
            insert into public."user" (id, email) values ('{aiAuthor}', 'author-{aiAuthor:N}@example.test');
            insert into public.membership (id, org_id, user_id, invited_email, status)
            values ('{aiMembership}', '{orgId}', '{aiAuthor}', 'author-{aiAuthor:N}@example.test', 'active')
            """);
        await scope.ExecuteAsync(
            $"""
            insert into public.notification
                (id, org_id, notification_key, template, locale, recipient_email, params, expires_at)
            values (gen_random_uuid(), '{orgId}', 'probe', 'invite', 'en', 'probe@example.test', jsonb_build_object(), now() + interval '1 hour');
            insert into public.invite_mail_secret (org_id, membership_id, invite_version, sealed_token)
            values ('{orgId}', '{aiMembership}', 1, 'sealed');
            insert into public.notification_preference (org_id, category, enabled)
            values ('{orgId}', 'quota_warning', false);
            insert into public.invite_mail_admission (org_id, recipient_hash)
            values ('{orgId}', decode(repeat('aa', 32), 'hex'))
            """);
        await SeedDraftAsync(scope, orgId, projectId, aiMembership);
        await SeedSupportGrantAsync(database, scope, orgId, projectId, aiAuthor);
        await scope.ExecuteAsync(
            """
            insert into public.project_ai_settings
                (id, org_id, project_id, version_no, description, languages, writing_style, coverage_strategy,
                 priority_criterion_critical, priority_criterion_high, priority_criterion_medium, priority_criterion_low,
                 exclusion_rules, step_detail, author_membership_id, content_hash)
            values (@id, @org_id, @project_id, 1, '', array['en', 'vi'], '', '', '', '', '', '', '', '',
                    @author_membership_id, 'sha256:' || repeat('ab', 32))
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId),
            ("author_membership_id", aiMembership));
        await scope.ExecuteAsync(
            """
            insert into public.api_token
                (id, org_id, project_id, name, prefix, token_hmac, pepper_version, permissions,
                 expires_at, created_by)
            values (@id, @org_id, @project_id, 'probe', 'mnopqrstuvwx', decode(repeat('02', 32), 'hex'), 1,
                    array['run:read'], now() + interval '30 days', @created_by)
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId),
            ("created_by", aiMembership));
        await scope.ExecuteAsync(
            """
            insert into public.ingest_token (id, org_id, project_id, name, prefix, token_hmac, pepper_version, scopes)
            values (@id, @org_id, @project_id, 'probe', 'abcdefghijkl', decode(repeat('00', 32), 'hex'), 1, array['run:create'])
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId));
        var caseId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.test_case (id, org_id, project_id, annotation_id, name, framework, first_seen_commit)
            values (@id, @org_id, @project_id, @annotation_id, 'probe', 'playwright', 'abcdef0')
            """,
            ("id", caseId),
            ("org_id", orgId),
            ("project_id", projectId),
            ("annotation_id", Guid.CreateVersion7()));
        await scope.ExecuteAsync(
            "insert into public.case_identity_source (id, org_id, case_id, source, raw_key, commit_sha) values (@id, @org_id, @case_id, 'annotation', 'k', 'abcdef0')",
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("case_id", caseId));
        await scope.ExecuteAsync(
            "insert into public.case_rename_history (id, org_id, case_id, from_path, to_path, commit_sha) values (@id, @org_id, @case_id, 'a', 'b', 'abcdef0')",
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("case_id", caseId));
        await scope.ExecuteAsync(
            "insert into public.case_import_identity (id, org_id, project_id, producer_id, suite_key, name_hash, display_name) "
            + "values (@id, @org_id, @project_id, 'jest-json', 'probe', @hash, 'probe identity')",
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId),
            ("hash", "sha256:" + new string('b', 64)));
        var testRevisionId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.test_revision (id, org_id, case_id, revision_hash, commit_sha, file_path, framework, content_sha256, assertion_hash)
            values (@id, @org_id, @case_id, @hash, 'abcdef0', 'a', 'playwright', @hash, @hash)
            """,
            ("id", testRevisionId),
            ("org_id", orgId),
            ("case_id", caseId),
            ("hash", "sha256:" + new string('a', 64)));
        var suiteId = Guid.CreateVersion7();
        var suiteRevisionId = Guid.CreateVersion7();
        var variantId = Guid.CreateVersion7();
        var memberId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            "insert into public.suite (id, org_id, project_id, name, slug) values (@id, @org_id, @project_id, 'probe', 'probe-suite')",
            ("id", suiteId),
            ("org_id", orgId),
            ("project_id", projectId));
        await scope.ExecuteAsync(
            """
            insert into public.suite_revision (id, org_id, suite_id, revision_no, revision_hash, shard_strategy, retry_policy)
            values (@id, @org_id, @suite_id, 1, @hash, '{"kind":"none"}', '{"max_retries":0}')
            """,
            ("id", suiteRevisionId),
            ("org_id", orgId),
            ("suite_id", suiteId),
            ("hash", "sha256:" + new string('a', 64)));
        await scope.ExecuteAsync(
            "insert into public.variant (id, org_id, project_id, variant_hash, params) values (@id, @org_id, @project_id, @hash, '{}')",
            ("id", variantId),
            ("org_id", orgId),
            ("project_id", projectId),
            ("hash", "sha256:" + new string('b', 64)));
        await scope.ExecuteAsync(
            """
            insert into public.suite_member (id, org_id, suite_revision_id, case_revision_id, variant_id, ordinal)
            select @id, @org_id, @suite_revision_id, r.id, @variant_id, 0 from public.test_revision r limit 1
            """,
            ("id", memberId),
            ("org_id", orgId),
            ("suite_revision_id", suiteRevisionId),
            ("variant_id", variantId));
        await scope.ExecuteAsync(
            "insert into public.case_dependency (id, org_id, suite_revision_id, parent_member_id, child_member_id) values (@id, @org_id, @suite_revision_id, @member_id, @member_id)",
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("suite_revision_id", suiteRevisionId),
            ("member_id", memberId));
        var fixtureId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            "insert into public.fixture (id, org_id, project_id, fixture_key) values (@id, @org_id, @project_id, 'probe-fixture')",
            ("id", fixtureId),
            ("org_id", orgId),
            ("project_id", projectId));
        await scope.ExecuteAsync(
            """
            insert into public.fixture_revision (id, org_id, fixture_id, project_id, fixture_key, revision_no, revision_hash, seed_version, resource_prefix, body_ref)
            values (@id, @org_id, @fixture_id, @project_id, 'probe-fixture', 1, @hash, 'v1', 'fx_0123456789abcdef', 'fixtures/probe.sql')
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("fixture_id", fixtureId),
            ("project_id", projectId),
            ("hash", "sha256:" + new string('d', 64)));
        var environmentId = Guid.CreateVersion7();
        var environmentRevisionId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            "insert into public.environment (id, org_id, project_id, environment_key, name) values (@id, @org_id, @project_id, 'staging', 'Staging')",
            ("id", environmentId),
            ("org_id", orgId),
            ("project_id", projectId));
        await scope.ExecuteAsync(
            """
            insert into public.environment_revision (id, org_id, project_id, environment_id, revision_no, base_urls, dependency_versions, revision_hash, created_by)
            values (@id, @org_id, @project_id, @environment_id, 1, '{}', '{}', @hash, 'probe')
            """,
            ("id", environmentRevisionId),
            ("org_id", orgId),
            ("project_id", projectId),
            ("environment_id", environmentId),
            ("hash", "sha256:" + new string('c', 64)));
        var manifestId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.manifest (id, org_id, project_id, manifest_hash, schema_version, suite_revision_id, environment_revision_id, shard_plan, matrix, env_needs, planned_count, document, verified_by)
            values (@id, @org_id, @project_id, @hash, 1, @suite_revision_id, @environment_revision_id, '{}', '{}', '{}', 0, '{}', 'probe')
            """,
            ("id", manifestId),
            ("org_id", orgId),
            ("project_id", projectId),
            ("hash", "sha256:" + new string('d', 64)),
            ("suite_revision_id", suiteRevisionId),
            ("environment_revision_id", environmentRevisionId));
        var runId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.run
                (id, org_id, project_id, manifest_id, suite_revision_id, environment_revision_id, collection_deadline_at, late_window_minutes)
            values (@id, @org_id, @project_id, @manifest_id, @suite_revision_id, @environment_revision_id, now() + interval '2 hours', 1440)
            """,
            ("id", runId),
            ("org_id", orgId),
            ("project_id", projectId),
            ("manifest_id", manifestId),
            ("suite_revision_id", suiteRevisionId),
            ("environment_revision_id", environmentRevisionId));
        // The immutable job document of that run (migration 0189): owner-seeded like the rest, so the fail-closed-zero
        // read has a row to hide.
        await scope.ExecuteAsync(
            """
            insert into public.job_spec (id, org_id, run_id, job_spec_hash, spec)
            values (@id, @org_id, @run_id, @job_spec_hash, '{}'::jsonb)
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("run_id", runId),
            ("job_spec_hash", "sha256:" + new string('e', 64)));
        // The durable cancel table (migration 0069): the request row for the run seeded above, written as the owner
        // like the rest of this seed. `state` keeps its 'requested' default, `requested_at` its `now()` default, and
        // the two deadlines keep the table's `kill_at >= soft_stop_deadline_at >= requested_at` order.
        await scope.ExecuteAsync(
            """
            insert into public.run_cancel_request
                (id, org_id, run_id, requested_by, soft_stop_deadline_at, kill_at)
            values (@id, @org_id, @run_id, @requested_by, now() + interval '1 minute', now() + interval '2 minutes')
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("run_id", runId),
            ("requested_by", Guid.CreateVersion7()));
        // The stuck-run sweep's repair marker (migration 0173), written as the app role like the rest of this seed:
        // the row names the run and one of the two repair steps the sweep records.
        await scope.ExecuteAsync(
            """
            insert into public.run_repair (id, org_id, run_id, action)
            values (@id, @org_id, @run_id, 'reconcile_retry')
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("run_id", runId));
        await scope.ExecuteAsync(
            """
            insert into public.planned_execution
                (id, org_id, run_id, execution_key, case_revision_id, variant_hash, target_env, shard_id)
            values (@id, @org_id, @run_id, @execution_key, @case_revision_id, @variant_hash, 'staging', 'shard-1')
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("run_id", runId),
            ("execution_key", new string('a', 64)),
            ("case_revision_id", testRevisionId),
            ("variant_hash", "sha256:" + new string('b', 64)));
        var policyRevisionId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.policy_revision (id, org_id, project_id, revision_no, hash, body, created_by)
            values (@id, @org_id, @project_id, 1, @hash, '{}', @created_by)
            """,
            ("id", policyRevisionId),
            ("org_id", orgId),
            ("project_id", projectId),
            ("hash", "sha256:" + new string('e', 64)),
            ("created_by", Guid.CreateVersion7()));
        await scope.ExecuteAsync(
            """
            insert into public.policy_activation (id, org_id, project_id, policy_revision_id, activated_by)
            values (@id, @org_id, @project_id, @policy_revision_id, @activated_by)
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId),
            ("policy_revision_id", policyRevisionId),
            ("activated_by", Guid.CreateVersion7()));
        var evaluationId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.evaluation
                (id, org_id, run_id, evidence_revision, policy_revision_id, policy_hash, manifest_hash,
                 completeness, outcome, decision, evaluator_version, mode, exceptions_hash, exceptions_as_of)
            values (@id, @org_id, @run_id, 1, @policy_revision_id, @hash, @manifest_hash, 'complete',
                    'all_passed', 'PASS', '1.0.0', 'live', @exceptions_hash, now())
            """,
            ("id", evaluationId),
            ("org_id", orgId),
            ("run_id", runId),
            ("policy_revision_id", policyRevisionId),
            ("hash", "sha256:" + new string('e', 64)),
            ("manifest_hash", "sha256:" + new string('d', 64)),
            ("exceptions_hash", "sha256:" + new string('f', 64)));
        await scope.ExecuteAsync(
            """
            insert into public.adapter_capability (id, org_id, name, protocol_major, protocol_minor, engine_family, engine_version, platforms, supports, mode)
            values (@id, @org_id, 'playwright', 1, 0, 'playwright', '1.63.0', '{linux-x64}', '{}', 'full')
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId));
        await scope.ExecuteAsync(
            """
            insert into public.waiver (id, org_id, project_id, scope, target_id, reason, requested_by, expires_at)
            values (@id, @org_id, @project_id, 'case', @target_id, 'probe', @requested_by, now() + interval '1 hour')
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId),
            ("target_id", Guid.CreateVersion7()),
            ("requested_by", Guid.CreateVersion7()));
        var membershipId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            "insert into public.membership (id, org_id, invited_email) values (@id, @org_id, @invited_email)",
            ("id", membershipId),
            ("org_id", orgId),
            ("invited_email", "dev@acme.test"));
        // The role key requires a member role that exists; the built-in viewer is read on the owner connection.
        var viewerRoleId = await scope.ScalarAsync<Guid>(
            "select id from public.role where org_id is null and code = 'viewer'");
        await scope.ExecuteAsync(
            "insert into public.membership_role (id, org_id, membership_id, role_id) values (@id, @org_id, @membership_id, @role_id)",
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("membership_id", membershipId),
            ("role_id", viewerRoleId));
        await scope.ExecuteAsync(
            """
            insert into public.quarantine_entry (id, org_id, project_id, case_id, owner, reason, expires_at)
            values (@id, @org_id, @project_id, @case_id, @owner, 'probe', now() + interval '1 hour')
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId),
            ("case_id", caseId),
            ("owner", membershipId));
        var endpointId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.webhook_endpoint
                (id, org_id, project_id, url, secret_ciphertext, secret_hint, created_by)
            values (@id, @org_id, @project_id, 'https://receiver.example/hook', '\x00'::bytea, 'abcd', @created_by)
            """,
            ("id", endpointId),
            ("org_id", orgId),
            ("project_id", projectId),
            ("created_by", membershipId));
        await scope.ExecuteAsync(
            """
            insert into public.webhook_outbound_delivery (id, org_id, project_id, endpoint_id, event_type, event_id)
            values (@id, @org_id, @project_id, @endpoint_id, 'evaluation.created', @event_id)
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId),
            ("endpoint_id", endpointId),
            ("event_id", evaluationId));
        await scope.ExecuteAsync(
            """
            insert into public.deploy_target (id, org_id, project_id, name)
            values (@id, @org_id, @project_id, 'staging')
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId));
        var poolId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.agent_pool (id, org_id, pool_key, concurrency_cap, capability)
            values (@id, @org_id, 'probe', 1, '{}'::jsonb)
            """,
            ("id", poolId),
            ("org_id", orgId));
        await scope.ExecuteAsync(
            """
            insert into public.agent_pool_project (id, org_id, pool_id, project_id)
            values (@id, @org_id, @pool_id, @project_id)
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("pool_id", poolId),
            ("project_id", projectId));
        // The agent identity tables (0195): one identity of that pool and one spent assertion id of it, so both
        // newly discovered tenant tables are populated for the fail-closed-zero read.
        var serviceIdentityId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.service_identity
                (id, org_id, pool_id, name, public_key, expires_at, created_by)
            values (@id, @org_id, @pool_id, 'probe', @public_key, now() + interval '30 days', @created_by)
            """,
            ("id", serviceIdentityId),
            ("org_id", orgId),
            ("pool_id", poolId),
            ("public_key", new byte[91]),
            ("created_by", membershipId));
        await scope.ExecuteAsync(
            """
            insert into public.agent_token_issue (org_id, service_identity_id, assertion_id, expires_at)
            values (@org_id, @service_identity_id, 'probe-assertion', now() + interval '1 minute')
            """,
            ("org_id", orgId),
            ("service_identity_id", serviceIdentityId));
        // The job tables (0198): one queued job of that run and pool and one lease held by that identity, so both
        // newly discovered tenant tables are populated for the fail-closed-zero read.
        var jobId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.job
                (id, org_id, run_id, shard_id, pool_id, capability_requirement, job_spec_hash, side_effecting,
                 run_namespace)
            values (@id, @org_id, @run_id, 'shard-1', @pool_id, '{}'::jsonb, @job_spec_hash, false, 'probe')
            """,
            ("id", jobId),
            ("org_id", orgId),
            ("run_id", runId),
            ("pool_id", poolId),
            ("job_spec_hash", "sha256:" + new string('e', 64)));
        await scope.ExecuteAsync(
            """
            insert into public.job_lease
                (id, org_id, job_id, service_identity_id, epoch, leased_at, heartbeat_at, expires_at)
            values (@id, @org_id, @job_id, @service_identity_id, 1, now(), now(), now() + interval '90 seconds')
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("job_id", jobId),
            ("service_identity_id", serviceIdentityId));
        var artifactId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.artifact
                (id, org_id, project_id, run_id, execution_key, attempt_no, kind, object_key, media_type, checksum, sensitivity)
            values (@id, @org_id, @project_id, @run_id, @execution_key, 1, 'trace', @object_key, 'application/zip', @checksum, 'normal')
            """,
            ("id", artifactId),
            ("org_id", orgId),
            ("project_id", projectId),
            ("run_id", runId),
            ("execution_key", new string('a', 64)),
            ("object_key", $"org/{orgId}/project/{projectId}/run/{runId}/attempt/{new string('a', 64)}/1/{artifactId}"),
            ("checksum", "sha256:" + new string('b', 64)));
        await scope.ExecuteAsync(
            """
            insert into public.artifact_kind_policy
                (id, org_id, project_id, kind, max_bytes, media_types, default_sensitivity)
            values (@id, @org_id, @project_id, 'trace', 1048576, array['application/zip'], 'normal')
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId));
        // 0071's redaction_rule: one declared rule for the kind the policy row above names, so the
        // fail-closed-zero assertions below cover the table a project configures its rules with, not an
        // empty one.
        await scope.ExecuteAsync(
            """
            insert into public.redaction_rule (id, org_id, project_id, kind, rule_type, name_pattern)
            values (@id, @org_id, @project_id, 'trace', 'header', 'authorization')
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId));
        // 0066's masking_event: one event naming the artifact above, so the discovered tenant set is never empty.
        await scope.ExecuteAsync(
            """
            insert into public.masking_event (id, org_id, artifact_id, pattern_class, hit_count, action)
            values (@id, @org_id, @artifact_id, 'aws_access_key', 1, 'flagged')
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("artifact_id", artifactId));
        // 0078's raw_report: one parse record naming that artifact and its run, under the parser release the
        // migration seeds, so the newly discovered tenant table is not empty for the fail-closed-zero read.
        var rawReportId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.raw_report
                (id, org_id, run_id, artifact_id, producer_kind, parser_id, parser_version, outcome,
                 declared_tests, observed_tests)
            values (@id, @org_id, @run_id, @artifact_id, 'pytest-junitxml', 'junit-pytest', '1.0.0', 'mapped', 1, 1)
            """,
            ("id", rawReportId),
            ("org_id", orgId),
            ("run_id", runId),
            ("artifact_id", artifactId));
        // 0081's raw_report_reprocess: one request naming that report, so the newly discovered tenant table is not
        // empty for the fail-closed-zero read either.
        await scope.ExecuteAsync(
            """
            insert into public.raw_report_reprocess
                (id, org_id, run_id, artifact_id, source_raw_report_id, parser_id, parser_version)
            values (@id, @org_id, @run_id, @artifact_id, @source_raw_report_id, 'junit-pytest', '1.0.0')
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("run_id", runId),
            ("artifact_id", artifactId),
            ("source_raw_report_id", rawReportId));
        await scope.ExecuteAsync(
            """
            insert into public.producer_slot (id, org_id, run_id, shard_index, producer_id)
            values (@id, @org_id, @run_id, 1, 'shard-1')
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("run_id", runId));
        var firstAttemptId = Guid.CreateVersion7();
        var retryAttemptId = Guid.CreateVersion7();
        foreach (var (attemptId, attemptNo) in new[] { (firstAttemptId, 1), (retryAttemptId, 2) })
        {
            await scope.ExecuteAsync(
                """
                insert into public.case_attempt
                    (id, org_id, run_id, execution_key, case_id, attempt_no, raw_status, normalized_status)
                values (@id, @org_id, @run_id, @execution_key, @case_id, @attempt_no, 'failed', 'failed')
                """,
                ("id", attemptId),
                ("org_id", orgId),
                ("run_id", runId),
                ("execution_key", new string('a', 64)),
                ("case_id", caseId),
                ("attempt_no", attemptNo));
        }

        // 0122's incident and incident_attempt: the first failing attempt files the incident and the retry attaches
        // to it, so both newly discovered tenant tables are populated for the fail-closed-zero read.
        var incidentId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.incident
                (id, org_id, project_id, run_id, attempt_id, case_id, case_revision_id, execution_key, engine)
            values (@id, @org_id, @project_id, @run_id, @attempt_id, @case_id, @case_revision_id, @execution_key, 'playwright')
            """,
            ("id", incidentId),
            ("org_id", orgId),
            ("project_id", projectId),
            ("run_id", runId),
            ("attempt_id", firstAttemptId),
            ("case_id", caseId),
            ("case_revision_id", testRevisionId),
            ("execution_key", new string('a', 64)));
        await scope.ExecuteAsync(
            """
            insert into public.incident_attempt (id, org_id, incident_id, attempt_id, attempt_no, result)
            values (@id, @org_id, @incident_id, @attempt_id, 2, 'failed')
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("incident_id", incidentId),
            ("attempt_id", retryAttemptId));
        await scope.ExecuteAsync(
            """
            insert into public.incident_label
                (id, org_id, incident_id, label, label_source, rule_id, rule_version, evidence_refs)
            values (@id, @org_id, @incident_id, 'unknown', 'rule', 'no_rule', 'tr1', '[]'::jsonb)
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("incident_id", incidentId));
        // The 04.1.1-T1 tables (migration 0034): one event and its batch receipt, both naming the slot
        // inserted above, so the tenant tables this suite discovers are never empty.
        await scope.ExecuteAsync(
            """
            insert into public.event
                (id, org_id, run_id, event_id, producer_id, sequence, execution_key, attempt_no, type, payload_hash)
            values (@id, @org_id, @run_id, @event_id, 'shard-1', 1, @execution_key, 1, 'test.step', @payload_hash)
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("run_id", runId),
            ("event_id", Guid.CreateVersion7()),
            ("execution_key", new string('a', 64)),
            ("payload_hash", "sha256:" + new string('b', 64)));
        await scope.ExecuteAsync(
            """
            insert into public.event_batch
                (id, org_id, run_id, producer_id, event_count, bytes_in, bytes_expanded, accepted, duplicate, request_id)
            values (@id, @org_id, @run_id, 'shard-1', 1, 256, 256, 1, 0, 'probe-request')
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("run_id", runId));

        // The 13.1.1-T1 tables (migration 0039): one row per org-scoped authoring table, chained by
        // their composite FKs, so the discovered tenant set is never empty.
        var featureNodeId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.feature_node (id, org_id, project_id, kind, title, position)
            values (@id, @org_id, @project_id, 'module', 'Shop', 0)
            """,
            ("id", featureNodeId),
            ("org_id", orgId),
            ("project_id", projectId));
        var checklistItemId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.checklist_item
                (id, org_id, project_id, feature_node_id, title, priority, state, source, position)
            values (@id, @org_id, @project_id, @feature_node_id, 'Checkout', 'high', 'active', 'manual', 0)
            """,
            ("id", checklistItemId),
            ("org_id", orgId),
            ("project_id", projectId),
            ("feature_node_id", featureNodeId));
        var manualTestCaseId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.manual_test_case
                (id, org_id, project_id, checklist_item_id, code, title, steps, priority, state, source)
            values (@id, @org_id, @project_id, @checklist_item_id, 'SHOP-001', 'Buy a sticker', '{"schemaVersion":1,"steps":[]}', 'high', 'draft', 'manual')
            """,
            ("id", manualTestCaseId),
            ("org_id", orgId),
            ("project_id", projectId),
            ("checklist_item_id", checklistItemId));
        await scope.ExecuteAsync(
            """
            insert into public.manual_case_link (id, org_id, project_id, manual_test_case_id, test_case_id)
            values (@id, @org_id, @project_id, @manual_test_case_id, @test_case_id)
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId),
            ("manual_test_case_id", manualTestCaseId),
            ("test_case_id", caseId));
        // The 13.3.1 intake (migration 0133): a text intake on the node above and the extraction slot holding it.
        var intakeId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.authoring_intake
                (id, org_id, project_id, feature_node_id, kind, input_text, media_type, declared_bytes, caps)
            values (@id, @org_id, @project_id, @feature_node_id, 'text', 'probe', 'text/plain', 5, '{}'::jsonb)
            """,
            ("id", intakeId),
            ("org_id", orgId),
            ("project_id", projectId),
            ("feature_node_id", featureNodeId));
        await scope.ExecuteAsync(
            """
            insert into public.authoring_intake_slot (id, org_id, slot, intake_id, lease_id, expires_at)
            values (@id, @org_id, 0, @intake_id, @lease_id, now() + interval '1 minute')
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("intake_id", intakeId),
            ("lease_id", Guid.CreateVersion7()));
        await scope.ExecuteAsync(
            "insert into public.authoring_code_counter (id, org_id, project_id) values (@id, @org_id, @project_id)",
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId));
        // The 13.1.2 authoring queue (migration 0067): a pending comment on the item above, authored by
        // the same membership the AI-settings row names. `affected_versions` is the target's version map
        // the apply locks, so it names the item and nothing else.
        var authoringChangeId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.authoring_change
                (id, org_id, project_id, target_id, change_type, payload, base_version, affected_versions, author_membership_id)
            values (@id, @org_id, @project_id, @target_id, 'comment', '{"body":"probe"}'::jsonb, 1,
                    jsonb_build_object(@target_id::text, 1), @author_membership_id)
            """,
            ("id", authoringChangeId),
            ("org_id", orgId),
            ("project_id", projectId),
            ("target_id", checklistItemId),
            ("author_membership_id", aiMembership));
        var lineageSourceId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.checklist_item
                (id, org_id, project_id, feature_node_id, title, priority, state, source, position)
            values (@id, @org_id, @project_id, @feature_node_id, 'Split sibling', 'medium', 'active', 'manual', 1)
            """,
            ("id", lineageSourceId),
            ("org_id", orgId),
            ("project_id", projectId),
            ("feature_node_id", featureNodeId));
        await scope.ExecuteAsync(
            """
            insert into public.checklist_item_lineage
                (id, org_id, project_id, from_item_id, to_item_id, relation, change_id, batch_id)
            values (@id, @org_id, @project_id, @from_item_id, @to_item_id, 'merged_into', @change_id, @batch_id)
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId),
            ("from_item_id", lineageSourceId),
            ("to_item_id", checklistItemId),
            ("change_id", authoringChangeId),
            ("batch_id", Guid.CreateVersion7()));
        var manualCaseVersionId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.authoring_version
                (id, org_id, project_id, entity_kind, entity_id, version_no, batch_id, change_kind, content, content_hash, source)
            values (@id, @org_id, @project_id, 'manual_test_case', @entity_id, 1, @batch_id, 'create', '{}'::jsonb, @hash, 'manual')
            """,
            ("id", manualCaseVersionId),
            ("org_id", orgId),
            ("project_id", projectId),
            ("entity_id", manualTestCaseId),
            ("batch_id", Guid.CreateVersion7()),
            ("hash", "sha256:" + new string('f', 64)));
        // The manual run, its pinned case and one appended result (migration 0172): owner-seeded like the rest.
        var manualRunId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.manual_run (id, org_id, project_id, name, build_label, created_by)
            values (@id, @org_id, @project_id, 'Probe run', 'probe-1', @created_by)
            """,
            ("id", manualRunId),
            ("org_id", orgId),
            ("project_id", projectId),
            ("created_by", aiMembership));
        var manualRunCaseId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.manual_run_case
                (id, org_id, project_id, manual_run_id, manual_test_case_id, authoring_version_id, position)
            values (@id, @org_id, @project_id, @manual_run_id, @manual_test_case_id, @authoring_version_id, 1)
            """,
            ("id", manualRunCaseId),
            ("org_id", orgId),
            ("project_id", projectId),
            ("manual_run_id", manualRunId),
            ("manual_test_case_id", manualTestCaseId),
            ("authoring_version_id", manualCaseVersionId));
        var manualResultId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.manual_result
                (id, org_id, project_id, manual_run_id, manual_run_case_id, seq, status, executed_by)
            values (@id, @org_id, @project_id, @manual_run_id, @manual_run_case_id, 1, 'passed', @executed_by)
            """,
            ("id", manualResultId),
            ("org_id", orgId),
            ("project_id", projectId),
            ("manual_run_id", manualRunId),
            ("manual_run_case_id", manualRunCaseId),
            ("executed_by", aiMembership));
        // One ready file of the run case and its link to the result (migration 0179), while the run is still open.
        var manualArtifactId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.artifact
                (id, org_id, project_id, manual_run_id, manual_run_case_id, kind, object_key, media_type, checksum,
                 sensitivity, scan_state, state, bytes, file_name)
            values (@id, @org_id, @project_id, @manual_run_id, @manual_run_case_id, 'screenshot', @object_key,
                    'image/png', @checksum, 'normal', 'pending', 'ready', 1, 'probe.png')
            """,
            ("id", manualArtifactId),
            ("org_id", orgId),
            ("project_id", projectId),
            ("manual_run_id", manualRunId),
            ("manual_run_case_id", manualRunCaseId),
            ("object_key", $"org/{orgId}/project/{projectId}/input/{manualArtifactId}"),
            ("checksum", "sha256:" + new string('b', 64)));
        await scope.ExecuteAsync(
            """
            insert into public.manual_result_artifact
                (id, org_id, project_id, manual_run_id, manual_run_case_id, result_id, artifact_id, sha256)
            values (@id, @org_id, @project_id, @manual_run_id, @manual_run_case_id, @result_id, @artifact_id, @sha256)
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId),
            ("manual_run_id", manualRunId),
            ("manual_run_case_id", manualRunCaseId),
            ("result_id", manualResultId),
            ("artifact_id", manualArtifactId),
            ("sha256", "sha256:" + new string('b', 64)));
        // The revision that freezes the run (migration 0176) and the closed state it requires: the deferred trigger
        // applies to the owner too, so both are written in this one transaction, at the revision's own instant.
        var manualEvidenceRevisionId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.manual_evidence_revision
                (id, org_id, project_id, manual_run_id, results, content_hash)
            values (@id, @org_id, @project_id, @manual_run_id, @results::jsonb, @content_hash)
            """,
            ("id", manualEvidenceRevisionId),
            ("org_id", orgId),
            ("project_id", projectId),
            ("manual_run_id", manualRunId),
            ("results", "[{\"manual_test_case_id\":\"" + manualTestCaseId.ToString("D")
                + "\",\"authoring_version_id\":\"" + manualCaseVersionId.ToString("D")
                + "\",\"run_case_id\":\"" + manualRunCaseId.ToString("D")
                + "\",\"result_id\":null,\"status\":null,\"executed_at\":null}]"),
            ("content_hash", "sha256:" + new string('d', 64)));
        await scope.ExecuteAsync(
            """
            update public.manual_run
               set state = 'closed',
                   closed_at = (select closed_at from public.manual_evidence_revision where id = @revision_id)
             where id = @manual_run_id
            """,
            ("revision_id", manualEvidenceRevisionId),
            ("manual_run_id", manualRunId));
        // The requirement head and its first version: the head number names the version inserted with it.
        var requirementId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.requirement (id, org_id, project_id, kind, title, feature_node_id, head_version_no)
            values (@id, @org_id, @project_id, 'user_story', 'Buy a sticker', @feature_node_id, 1)
            """,
            ("id", requirementId),
            ("org_id", orgId),
            ("project_id", projectId),
            ("feature_node_id", featureNodeId));
        var requirementVersionId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.requirement_version
                (id, org_id, project_id, requirement_id, version_no, body, content_hash, source)
            values (@id, @org_id, @project_id, @requirement_id, 1, 'probe', @hash, 'manual')
            """,
            ("id", requirementVersionId),
            ("org_id", orgId),
            ("project_id", projectId),
            ("requirement_id", requirementId),
            ("hash", "sha256:" + new string('e', 64)));
        // A link pins that version to the checklist item above; exactly one target column is set.
        await scope.ExecuteAsync(
            """
            insert into public.requirement_link
                (id, org_id, project_id, requirement_id, requirement_version_id, checklist_item_id)
            values (@id, @org_id, @project_id, @requirement_id, @requirement_version_id, @checklist_item_id)
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId),
            ("requirement_id", requirementId),
            ("requirement_version_id", requirementVersionId),
            ("checklist_item_id", checklistItemId));
        // A review (migration 0146) reads a second version against the pinned one; link_id carries no foreign key.
        var reviewedVersionId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.requirement_version
                (id, org_id, project_id, requirement_id, version_no, body, content_hash, source)
            values (@id, @org_id, @project_id, @requirement_id, 2, 'probe v2', @hash, 'manual')
            """,
            ("id", reviewedVersionId),
            ("org_id", orgId),
            ("project_id", projectId),
            ("requirement_id", requirementId),
            ("hash", "sha256:" + new string('d', 64)));
        await scope.ExecuteAsync(
            """
            insert into public.requirement_link_review
                (id, org_id, project_id, requirement_id, link_id, pinned_version_id, reviewed_version_id, reason)
            values (@id, @org_id, @project_id, @requirement_id, @link_id, @pinned, @reviewed, 'probe')
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId),
            ("requirement_id", requirementId),
            ("link_id", Guid.CreateVersion7()),
            ("pinned", requirementVersionId),
            ("reviewed", reviewedVersionId));
        await scope.ExecuteAsync(
            """
            insert into public.tracker_item_link (id, org_id, project_id, tracker_item_id, manual_test_case_id)
            values (@id, @org_id, @project_id, @tracker_item_id, @manual_test_case_id)
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId),
            ("tracker_item_id", trackerBugId),
            ("manual_test_case_id", manualTestCaseId));
        // One reserved filing (migration 0183) from the manual result above, so the filing table has a row to hide.
        await scope.ExecuteAsync(
            """
            insert into public.tracker_issue_operation
                (id, org_id, project_id, connection_id, provider, requested_by_membership_id, manual_result_id,
                 client_issue_id, target_resource_id, content_hash, evidence_url)
            select @id, r.org_id, r.project_id, c.id, c.provider, r.executed_by, r.id, @id, 'probe', @content_hash,
                   'https://app.example.test/e'
              from public.manual_result r
              join public.tracker_connection c on c.org_id = r.org_id and c.project_id = r.project_id
             where r.org_id = @org_id
             limit 1
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("content_hash", "sha256:" + new string('a', 64)));
        // The registered script and its one bound step (migration 0174): owner-written, so the fail-closed-zero
        // read has a row in each table to hide.
        var scriptId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.generated_script
                (id, org_id, project_id, manual_test_case_id, manual_case_version_no, environment_name,
                 environment_url_hash, content, content_hash, lint_state, bound_count, unbound_count,
                 not_applicable_count, created_by)
            values (@id, @org_id, @project_id, @manual_test_case_id, 1, 'staging', @hash,
                    '// evidgate.script: probe', @hash, 'unavailable', 1, 0, 0, @created_by)
            """,
            ("id", scriptId),
            ("org_id", orgId),
            ("project_id", projectId),
            ("manual_test_case_id", manualTestCaseId),
            ("hash", "sha256:" + new string('a', 64)),
            ("created_by", membershipId));
        await scope.ExecuteAsync(
            """
            insert into public.generated_script_step
                (id, org_id, project_id, script_id, step_no, binding_state, binding_source, locator_strategy,
                 locator_value, locator_name, pre_action_check)
            values (@id, @org_id, @project_id, @script_id, 1, 'bound', 'rules', 'role', 'button', 'Save',
                    '{"exists": true, "unique": true, "visible": true, "enabled": true}'::jsonb)
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId),
            ("script_id", scriptId));
        // The approved revision and the newest testability snapshot (migrations 0186, 0187): owner-written so the
        // fail-closed-zero read has a row of each table to hide. The revision copies the script's own identity.
        await scope.ExecuteAsync(
            """
            insert into public.script_revision
                (id, org_id, project_id, script_id, manual_test_case_id, manual_case_version_no, content,
                 content_hash, lint_state, approved_by)
            values (@id, @org_id, @project_id, @script_id, @manual_test_case_id, 1, '// evidgate.script: probe',
                    @hash, 'unavailable', @approved_by)
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId),
            ("script_id", scriptId),
            ("manual_test_case_id", manualTestCaseId),
            ("hash", "sha256:" + new string('a', 64)),
            ("approved_by", membershipId));
        await scope.ExecuteAsync(
            """
            insert into public.project_testability_snapshot
                (id, org_id, project_id, score, formula_version, evidence_counts)
            values (@id, @org_id, @project_id, 50, 1, '{}'::jsonb)
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId));
        var reportId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.test_report
                (id, org_id, project_id, job_id, scope_kind, selected_ids, sections, language,
                 schema_version, pinned_versions, payload, content_hash)
            values (@id, @org_id, @project_id, @job_id, 'requirements',
                jsonb_build_array(@requirement_id::text), '["test_plan"]'::jsonb, 'en',
                1, '{}'::jsonb, '{}'::jsonb, @content_hash)
            """,
            ("id", reportId),
            ("org_id", orgId),
            ("project_id", projectId),
            ("job_id", Guid.CreateVersion7()),
            ("requirement_id", requirementId),
            ("content_hash", "sha256:" + new string('a', 64)));
        await scope.ExecuteAsync(
            """
            insert into public.test_report_share
                (id, org_id, project_id, report_id, prefix, token_hmac, pepper_version, expires_at)
            values (@id, @org_id, @project_id, @report_id, @prefix, decode(repeat('00', 32), 'hex'), 1,
                now() + interval '1 day')
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId),
            ("report_id", reportId),
            ("prefix", Guid.NewGuid().ToString("N")[..12]));
        await scope.ExecuteAsync(
            """
            insert into public.usage_ledger_entry (id, org_id, project_id, metric, quantity, unit, period, billing_key, occurred_at)
            values (@id, @org_id, @project_id, 'results', 1, 'count', '2026-10', 'probe:guc', now())
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId));
        await scope.ExecuteAsync(
            """
            insert into public.usage_rollup (id, org_id, project_id, period, metric, total_quantity, row_count, computed_at)
            values (@id, @org_id, @project_id, '2026-10', 'results', 1, 1, now())
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId));
        // 0076's duplicate tally: one counted attempt for the ledger row above, so the discovered tenant set is
        // never empty and the fail-closed zero below has a row to hide.
        await scope.ExecuteAsync(
            """
            insert into public.usage_duplicate_attempt (id, org_id, billing_key, attempts, first_seen_at, last_seen_at)
            values (@id, @org_id, 'probe:guc', 1, now(), now())
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId));
        // 0077's quota counter: one limit for the org and one for its project, because the counter is an
        // org-scoped table the discovery walks like any other.
        await scope.ExecuteAsync(
            """
            insert into public.quota_counter (id, org_id, project_id, period, metric, used, quota_limit)
            values (@id, @org_id, @project_id, '2026-10', 'results', 1, 100)
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId));
        await scope.ExecuteAsync(
            """
            insert into public.quota_counter (id, org_id, project_id, period, metric, used, quota_limit)
            values (@id, @org_id, null, '2026-10', 'results', 0, 100)
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId));
        // 0205's missing-usage sweep position: one per organization.
        await scope.ExecuteAsync(
            """
            insert into public.usage_sweep_cursor (id, org_id, through_created_at, through_batch_id)
            values (@id, @org_id, now(), @batch_id)
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("batch_id", Guid.CreateVersion7()));
        // The issued billing statement: a tenant table the discovery walks like any other, so the
        // fail-closed zero below has a document to hide.
        await scope.ExecuteAsync(
            """
            insert into public.billing_statement
                (id, org_id, period, kind, total_amount, currency, line_count, content_hash, worksheet_json,
                 issued_by, issued_at)
            values (@id, @org_id, '2026-10', 'invoice', 1, 'USD', 1, @content_hash, '{}'::jsonb, @issued_by, now())
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("content_hash", new string('a', 64)),
            ("issued_by", Guid.CreateVersion7()));
        // The 05.3.2-T5 table (migration 0049): revision 1 of the run seeded above — the insert
        // trigger refuses any number but the run's max + 1. `missing` keeps its '{}' default, which
        // is what the "complete has no missing codes" CHECK requires.
        await scope.ExecuteAsync(
            """
            insert into public.evidence_revision
                (id, org_id, run_id, revision_no, completeness, event_watermark, manifest_hash)
            values (@id, @org_id, @run_id, 1, 'complete', 0, 'sha256:probe')
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("run_id", runId));
        // The 11.5.1-T5 table (migration 0053): one event with ids/hashes only in `details`.
        await scope.ExecuteAsync(
            """
            insert into public.security_event (id, org_id, project_id, type, severity, actor, details)
            values (@id, @org_id, @project_id, 'auth_failure', 'warning', '{"kind":"user","id":"probe"}', '{}')
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId));

        // The 08.5.1-T1.1 tables (migration 0054): the owner is the only role that can complete either
        // row — the app role's INSERT grant omits both NOT NULL caps — which is why this seed runs on the
        // owner connection this method opened. One call attempt and one budget counter for the org, so
        // the fail-closed-zero assertions below have a row to hide.
        var callId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.healing_llm_call
                (id, org_id, project_id, purpose, model, prompt_version, status)
            values (@id, @org_id, @project_id, 'authoring_generation', 'probe-model', 'v1', 'ok')
            """,
            ("id", callId),
            ("org_id", orgId),
            ("project_id", projectId));
        // The AI consent and its evidence row (migration 0142), owner-seeded so both tenant tables have
        // a row the fail-closed-zero read must hide.
        var optinId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.healing_optin
                (id, org_id, provider, scope, requested_by, requested_expires_at)
            values (@id, @org_id, 'mock', '{"all": true}'::jsonb, @requested_by, now() + interval '1 hour')
            """,
            ("id", optinId),
            ("org_id", orgId),
            ("requested_by", Guid.CreateVersion7()));
        // The transfer intent of one unsent attempt (migration 0147), naming the consent above and the project.
        await scope.ExecuteAsync(
            """
            insert into public.ai_transfer_intent
                (id, org_id, project_id, purpose, model, prompt_version, attempt, provider, optin_id,
                 request_hash, redaction_report, tokens, cost)
            values (@id, @org_id, @project_id, 'authoring_generation', 'probe-model', 'v1', 1, 'mock', @optin_id,
                    @hash, '{}'::jsonb, 0, 0)
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId),
            ("optin_id", optinId),
            ("hash", "sha256:" + new string('d', 64)));
        await scope.ExecuteAsync(
            """
            insert into public.cross_border_transfer_evidence
                (id, org_id, project_id, provider, optin_id, call_id, redaction_report_hash, data_categories)
            values (@id, @org_id, @project_id, 'mock', @optin_id, @call_id, @hash, array['prompt'])
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId),
            ("optin_id", optinId),
            ("call_id", callId),
            ("hash", "sha256:" + new string('a', 64)));
        await scope.ExecuteAsync(
            """
            insert into public.healing_llm_budget
                (id, org_id, project_id, period, period_start, period_cap_cost, period_cap_tokens)
            values (@id, @org_id, @project_id, 'daily', current_date, 1, 1)
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId));

        // The provider-call redaction report (migration 0136): one row, so the zero-rows check has data to hide.
        await scope.ExecuteAsync(
            """
            insert into public.healing_redaction_report
                (id, org_id, project_id, purpose, rule_version, report, report_hash)
            values (@id, @org_id, @project_id, 'authoring_generation', 'probe-v1', '{}'::jsonb, @hash)
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("project_id", projectId),
            ("hash", "sha256:" + new string('a', 64)));

        // The release tables (migration 0072): one draft release with one component bound to the
        // environment revision seeded above, and one release_run bound to the run seeded above. The draft
        // state is what lets the component INSERT through the trigger; the release is created by the
        // owner because the app role's INSERT grant omits `state` (it is always the default draft).
        var releaseId = Guid.CreateVersion7();
        await scope.ExecuteAsync(
            """
            insert into public.release (id, org_id, project_id, name, created_by)
            values (@id, @org_id, @project_id, 'probe-release', 'probe')
            """,
            ("id", releaseId),
            ("org_id", orgId),
            ("project_id", projectId));
        await scope.ExecuteAsync(
            """
            insert into public.release_component (id, org_id, release_id, component_key, digest, environment_revision_id)
            values (@id, @org_id, @release_id, 'web', @digest, @environment_revision_id)
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("release_id", releaseId),
            ("digest", "sha256:" + new string('a', 64)),
            ("environment_revision_id", environmentRevisionId));
        await scope.ExecuteAsync(
            """
            insert into public.release_run (id, org_id, release_id, run_id, component_key)
            values (@id, @org_id, @release_id, @run_id, 'web')
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("release_id", releaseId),
            ("run_id", runId));
        await scope.ExecuteAsync(
            """
            insert into public.release_decision
                (id, org_id, release_id, policy_revision_id, component_evaluations, completeness, decision, inputs_hash)
            values (@id, @org_id, @release_id, @policy_revision_id, '[]'::jsonb, 'incomplete', 'INCONCLUSIVE', @inputs_hash)
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId),
            ("release_id", releaseId),
            ("policy_revision_id", policyRevisionId),
            ("inputs_hash", "sha256:" + new string('b', 64)));

        // The run history (migration 0082): the run inserted above already records its creation row through the
        // trigger on public.run; these two transitions add the edges the state machine allows, so the seed covers real
        // state changes and the table the discovery walks is populated rather than merely present.
        await scope.ExecuteAsync(
            "update public.run set state = 'queued' where org_id = @org_id and id = @run_id",
            ("org_id", orgId),
            ("run_id", runId));
        await scope.ExecuteAsync(
            "update public.run set state = 'running' where org_id = @org_id and id = @run_id",
            ("org_id", orgId),
            ("run_id", runId));

        var generationId = await SeedGenerationAsync(scope, orgId, projectId);
        await SeedRoleProfilesAsync(scope, orgId, projectId, aiMembership, generationId);
        await SeedStorageUsageAsync(scope, orgId, projectId);
        await SeedHostedRunAsync(scope, orgId, projectId, runId);
        // Migration 0191: one pin of the approved revision seeded above, its pending marker and one evidence row.
        await scope.ExecuteAsync(
            """
            insert into public.script_run_pin (id, org_id, project_id, run_id, script_id, content_hash)
            select @id, sr.org_id, sr.project_id, r.id, sr.script_id, sr.content_hash
              from public.script_revision sr
              join public.run r on r.org_id = sr.org_id and r.project_id = sr.project_id
              join public.evidence_revision er on er.org_id = r.org_id and er.run_id = r.id
             where sr.org_id = @org_id
             limit 1
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId));
        await scope.ExecuteAsync(
            """
            insert into public.script_run_pending (id, org_id, project_id, run_id, script_id)
            select @id, org_id, project_id, run_id, script_id from public.script_run_pin where org_id = @org_id
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId));
        await scope.ExecuteAsync(
            """
            insert into public.generated_script_run
                (id, org_id, project_id, script_id, run_id, evidence_revision_id, revision_no, outcome, reason,
                 run_origin, finished_at)
            select @id, p.org_id, p.project_id, p.script_id, p.run_id, er.id, er.revision_no, 'excluded',
                   'origin_not_ci', 'unknown', now()
              from public.script_run_pin p
              join public.evidence_revision er on er.org_id = p.org_id and er.run_id = p.run_id
             where p.org_id = @org_id
             limit 1
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", orgId));
        await SeedCandidateAsync(scope, orgId, projectId, incidentId, artifactId);

        await scope.CommitAsync();
    }
}
