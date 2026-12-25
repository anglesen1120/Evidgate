using Evidgate.Modules.Healing.Contracts;
using Evidgate.Modules.Healing.Infrastructure.Persistence;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

// Retrieval over real PostgreSQL: tenant and project isolation, the subject excluded, labels, statement budget and the
// two retrieval indexes.
public sealed partial class IncidentRecordingTests
{
    private static readonly DateTimeOffset RetrievalBase = new(2026, 2, 1, 0, 0, 0, TimeSpan.Zero);

    private static string RetrievalFingerprint(char hex) => "sha256:" + new string(hex, 64);

    [Fact]
    public async Task Retrieval_Never_Returns_AnotherOrg_Or_Projects_Incident_With_Same_Fingerprint()
    {
        var (world, otherProject) = await StartTwoProjectsAsync(6);
        await using var worldScope = world;
        await using var otherOrgWorld = await StartAsync(1);
        var fingerprint = RetrievalFingerprint('a');
        var subject = await SeedSubjectAsync(world, fingerprint);
        var sameProject = await SeedCapturedAsync(world, 1, fingerprint);
        var otherProjectIncident = await SeedCapturedInOwnRunAsync(world, otherProject, fingerprint);
        await SeedCapturedAsync(otherOrgWorld, 0, fingerprint);

        var results = await RetrieveAsync(world, subject, 20);

        results.Select(row => row.IncidentId).ShouldBe([sameProject]);
        results.ShouldNotContain(row => row.IncidentId == otherProjectIncident || row.IncidentId == subject);
        await using (var caller = await ContractScope.BeginAsync(world.Api, world.Org))
        {
            var query = caller.Resolve<IRetrievalQuery>();
            (await query.FindAsync(otherProject, subject, 20, Ct)).ShouldBeEmpty("the subject belongs to another project");
        }

        // The rows exist with the identical fingerprint: the explicit project and org filters are what excluded them.
        (await fixture.ScalarAsync<int>(world.Database,
            $"select count(*)::int from public.incident where org_id = '{world.Org:D}' and fingerprint = '{fingerprint}'"))
            .ShouldBe(3);
        (await fixture.ScalarAsync<int>(world.Database,
            $"select count(*)::int from public.incident where fingerprint = '{fingerprint}'")).ShouldBe(4);
        await using (var app = await TenantScope.BeginAsync(fixture.AppConnectionString(world.Database), world.Org))
        {
            // RLS alone leaves the other project's row visible; dropping the project predicate would return it.
            (await app.ScalarAsync<int>(
                $"select count(*)::int from public.incident where fingerprint = '{fingerprint}'")).ShouldBe(3);
        }
    }

    [Fact]
    public async Task Retrieval_Excludes_Subject_And_Returns_ARow_Found_By_Both_Statements_Once()
    {
        await using var world = await StartAsync(4);
        var fingerprint = RetrievalFingerprint('b');
        var subject = await SeedSubjectAsync(world, fingerprint);
        var both = await SeedCapturedAsync(world, 1, fingerprint, errorClass: "timeout");
        var sameClassOnly = await SeedCapturedAsync(world, 2, RetrievalFingerprint('c'), errorClass: "timeout");
        var unrelated = await SeedCapturedAsync(world, 3, RetrievalFingerprint('d'), errorClass: "navigation");
        var later = await SeedCapturedInOwnRunAsync(
            world, world.Project, fingerprint, createdAt: RetrievalBase.AddDays(2));

        var results = await RetrieveAsync(world, subject, 20);

        results.Select(row => row.IncidentId).ShouldBe([both, sameClassOnly]);
        results.ShouldNotContain(row => row.IncidentId == unrelated || row.IncidentId == subject || row.IncidentId == later);
        results.Single(row => row.IncidentId == both).RankClass.ShouldBe(IncidentRankClass.SameLocator);
        results.Single(row => row.IncidentId == sameClassOnly).RankClass.ShouldBe(IncidentRankClass.SameErrorClass);
    }

    [Fact]
    public async Task Retrieval_Leaves_Out_Incidents_Of_The_Subjects_Own_Run()
    {
        await using var world = await StartAsync(2);
        var fingerprint = RetrievalFingerprint('9');
        // The sibling shares fingerprint and error class and is older: only its run keeps it out of both statements.
        await SeedCapturedAsync(world, 0, fingerprint);
        var subject = await SeedCapturedAsync(world, 1, fingerprint);
        var otherRun = await SeedCapturedInOwnRunAsync(world, world.Project, fingerprint);

        var results = await RetrieveAsync(world, subject, 20);

        results.Select(row => row.IncidentId).ShouldBe([otherRun]);
    }

    [Fact]
    public async Task Retrieval_Uncaptured_Or_Missing_Subject_IsEmpty_With_OneStatement()
    {
        await using var world = await StartAsync(1);
        var pending = await PendingIncidentAsync(world);

        world.Api.Statements.Clear();
        (await RetrieveAsync(world, pending, 20)).ShouldBeEmpty();
        var pendingStatements = RetrievalStatements(world.Api.Statements.Snapshot());
        pendingStatements.Count.ShouldBe(1, Join(pendingStatements));
        pendingStatements[0].ShouldContain("public.incident");

        world.Api.Statements.Clear();
        (await RetrieveAsync(world, Guid.CreateVersion7(), 20)).ShouldBeEmpty();
        var missingStatements = RetrievalStatements(world.Api.Statements.Snapshot());
        missingStatements.Count.ShouldBe(1, Join(missingStatements));
    }

    [Fact]
    public async Task Retrieval_Returns_The_Current_Label_And_Source_And_Ignores_Superseded()
    {
        await using var world = await StartAsync(4);
        var fingerprint = RetrievalFingerprint('e');
        var subject = await SeedSubjectAsync(world, fingerprint);
        var labelled = await SeedCapturedAsync(world, 1, fingerprint);
        var unlabeled = await SeedCapturedAsync(world, 2, fingerprint);
        var oldLabel = Guid.CreateVersion7();
        var currentLabel = Guid.CreateVersion7();
        await using (var owner = await OwnerScopeAsync(world))
        {
            (await owner.ExecuteAsync(
                """
                insert into public.incident_label
                  (id, org_id, incident_id, label, label_source, rule_id, rule_version, evidence_refs, created_at)
                values (@id, @org_id, @incident_id, 'product_defect', 'rule', 'locator_missing_on_action', 'tr1',
                        '[]'::jsonb, @created_at)
                """,
                ("id", oldLabel), ("org_id", world.Org), ("incident_id", labelled),
                ("created_at", RetrievalBase.AddMinutes(-2)))).ShouldBe(1);
            (await owner.ExecuteAsync(
                "update public.incident_label set superseded_by = @new_id where org_id = @org_id and id = @old_id",
                ("new_id", currentLabel), ("org_id", world.Org), ("old_id", oldLabel))).ShouldBe(1);
            (await owner.ExecuteAsync(
                """
                insert into public.incident_label
                  (id, org_id, incident_id, label, label_source, evidence_refs, created_at)
                values (@id, @org_id, @incident_id, 'test_drift', 'model', '[]'::jsonb, @created_at)
                """,
                ("id", currentLabel), ("org_id", world.Org), ("incident_id", labelled),
                ("created_at", RetrievalBase.AddMinutes(-1)))).ShouldBe(1);
            await owner.CommitAsync();
        }

        var results = await RetrieveAsync(world, subject, 20);
        var labelledRow = results.Single(row => row.IncidentId == labelled);
        labelledRow.Label.ShouldBe("test_drift");
        labelledRow.LabelSource.ShouldBe("model");
        var unlabeledRow = results.Single(row => row.IncidentId == unlabeled);
        unlabeledRow.Label.ShouldBeNull();
        unlabeledRow.LabelSource.ShouldBeNull();
    }

    [Fact]
    public async Task Retrieval_Uses_AtMost_Two_Statements()
    {
        await using var world = await StartAsync(4);
        var fingerprint = RetrievalFingerprint('f');
        var subject = await SeedSubjectAsync(world, fingerprint);
        await SeedCapturedAsync(world, 1, fingerprint);
        await SeedCapturedAsync(world, 2, RetrievalFingerprint('1'), errorClass: "timeout");

        world.Api.Statements.Clear();
        var results = await RetrieveAsync(world, subject, 20);
        var statements = RetrievalStatements(world.Api.Statements.Snapshot());

        results.Count.ShouldBe(2);
        statements.Count.ShouldBe(2, Join(statements));
        statements.ShouldAllBe(statement => statement.Contains("public.incident", StringComparison.Ordinal));
        statements.ShouldContain(statement => statement.Contains("cross join lateral", StringComparison.Ordinal));
        statements.ShouldContain(statement => statement.Contains("i.error_class =", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Retrieval_K_Outside_One_To_Twenty_Is_Refused()
    {
        await using var world = await StartAsync(1);
        var subject = await SeedCapturedAsync(world, 0, RetrievalFingerprint('2'));
        await using var caller = await ContractScope.BeginAsync(world.Api, world.Org);
        var query = caller.Resolve<IRetrievalQuery>();

        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => query.FindAsync(world.Project, subject, 0, Ct));
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => query.FindAsync(world.Project, subject, 21, Ct));
        (await query.FindAsync(world.Project, subject, 20, Ct)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Retrieval_Explain_AsApp_Uses_Both_Retrieval_Indexes_On_10000_Incidents()
    {
        await using var owned = await fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartDedicatedAsync(owned.Name);
        await SeedPlanIncidentsAsync(world);
        const string shared = "sha256:cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc";
        var org = world.Org;
        var project = world.Project;
        await CapturePlanAsync(world, shared);
        await fixture.ExecuteAsync(world.Database, "analyze public.incident");
        var subject = await fixture.ScalarAsync<Guid>(
            world.Database,
            $"select id from public.incident where org_id = '{org:D}' and project_id = '{project:D}' "
            + "and error_class = 'timeout' order by created_at desc, id desc limit 1");
        var subjectRun = await fixture.ScalarAsync<Guid>(
            world.Database, $"select run_id from public.incident where id = '{subject:D}'");
        var subjectCreatedAt = await fixture.ScalarAsync<DateTime>(
            world.Database, $"select created_at from public.incident where id = '{subject:D}'");
        var sharedCount = await fixture.ScalarAsync<int>(
            world.Database, $"select count(*)::int from public.incident where org_id = '{org:D}' and fingerprint = '{shared}'");
        sharedCount.ShouldBe(41);

        var fingerprintPlan = await ExplainRetrievalAsAppAsync(
            world, IncidentRetrievalStore.SubjectAndFingerprint,
            ("project_id", project), ("incident_id", subject));
        var fingerprintNodes = PlanJson.Nodes(fingerprintPlan);
        PlanJson.UsesIndex(fingerprintNodes, "incident_project_fingerprint_recent").ShouldBeTrue(fingerprintPlan);
        PlanJson.ScansSequentially(fingerprintNodes, "incident").ShouldBeFalse(fingerprintPlan);

        var errorPlan = await ExplainRetrievalAsAppAsync(
            world, IncidentRetrievalStore.ErrorClass,
            ("project_id", project), ("incident_id", subject), ("error_class", "timeout"),
            ("run_id", subjectRun), ("created_at", subjectCreatedAt));
        var errorNodes = PlanJson.Nodes(errorPlan);
        PlanJson.UsesIndex(errorNodes, "incident_project_error_class").ShouldBeTrue(errorPlan);
        PlanJson.ScansSequentially(errorNodes, "incident").ShouldBeFalse(errorPlan);

        var results = await RetrieveAsync(world, subject, 20);
        results.Count.ShouldBe(20);
        results.ShouldNotContain(row => row.IncidentId == subject);
        results.ShouldAllBe(row => row.Explanation.Count > 0);
    }

    private async Task<(World World, Guid OtherProject)> StartTwoProjectsAsync(int executions)
    {
        var database = await fixture.SharedDatabaseAsync();
        var api = hosts.RealResolver(database);
        var client = api.CreateClient();
        var user = Guid.CreateVersion7();
        var org = await CreateOrgAsync(client, user, Unique.Slug("incident"));
        var first = await CreateProjectAsync(client, user, org, "incident-probe");
        var second = await CreateProjectAsync(client, user, org, "retrieval-other");
        var plan = await EvaluationPlanSeeder.SeedAsync(fixture, database, org, executions);
        var planProject = await fixture.ScalarAsync<Guid>(
            database, $"select project_id from public.run where org_id = '{org:D}' and id = '{plan.RunId:D}'");
        var other = planProject == first ? second : first;
        return (new World(api, client, database, org, planProject, plan), other);
    }

    private async Task<Guid> SeedCapturedAsync(
        World world, int index, string fingerprint, string errorClass = "timeout",
        string? oldLocator = "#save-button", string? oldLocatorName = null,
        string? errorText = "Timeout waiting for the save button", string engine = "playwright",
        DateTimeOffset? createdAt = null)
    {
        var attempt = await AttemptAsync(world, index, 1, "failed");
        return await InsertCapturedAsync(
            world, world.Plan.RunId, world.Project, index, attempt, fingerprint, errorClass, oldLocator,
            oldLocatorName, errorText, engine, createdAt);
    }

    /// <summary>Captures every seeded plan incident and gives the newest 41 timeouts one shared fingerprint.</summary>
    private async Task CapturePlanAsync(World world, string shared)
    {
        await using var owner = await OwnerScopeAsync(world);
        (await owner.ExecuteAsync(
            """
            update public.incident i
               set error_text = 'Timeout waiting for the save button ' || left(i.id::text, 8),
                   error_text_truncated = false,
                   error_class = case when abs(hashtext(i.id::text)::bigint) % 10 = 0 then 'timeout' else 'assertion_mismatch' end,
                   locator_strategy = 'css',
                   old_locator = '#row-' || (abs(hashtext(i.id::text)::bigint) % 200)::text,
                   locator_action = 'click',
                   suite_revision_id = r.suite_revision_id,
                   environment_revision_id = r.environment_revision_id,
                   redaction_report_hash = 'sha256:' || repeat('a', 64),
                   context_missing = '[]'::jsonb,
                   content_hash = 'sha256:' || repeat('b', 64),
                   fingerprint_version = 'fp1',
                   fingerprint = case when i.id in (
                       select t.id from (
                           select id, row_number() over (order by created_at desc, id desc) as rn
                             from public.incident
                            where org_id = @org_id and project_id = @project_id
                              and abs(hashtext(id::text)::bigint) % 10 = 0
                       ) t where t.rn <= 41) then @shared
                     else 'sha256:' || md5(i.id::text) || md5(i.id::text) end
              from public.run r
             where r.org_id = i.org_id and r.id = i.run_id
               and i.org_id = @org_id and i.project_id = @project_id
            """,
            ("shared", shared), ("org_id", world.Org), ("project_id", world.Project))).ShouldBe(10_000);
        await owner.CommitAsync();
    }

    private Task<Guid> SeedSubjectAsync(World world, string fingerprint, string errorClass = "timeout") =>
        SeedCapturedInOwnRunAsync(world, world.Project, fingerprint, errorClass, RetrievalBase.AddDays(1));

    private async Task<Guid> SeedCapturedInOwnRunAsync(
        World world, Guid projectId, string fingerprint, string errorClass = "timeout",
        DateTimeOffset? createdAt = null)
    {
        var run = await RunRowSeeder.SeedRunAsync(fixture, world.Database, world.Org, projectId: projectId);
        var caseId = await fixture.ScalarAsync<Guid>(
            world.Database,
            $"select id from public.test_case where org_id = '{world.Org:D}' and project_id = '{projectId:D}' limit 1");
        var revisionId = await fixture.ScalarAsync<Guid>(
            world.Database,
            $"select id from public.test_revision where org_id = '{world.Org:D}' and case_id = '{caseId:D}' limit 1");
        var attempt = Guid.CreateVersion7();
        var incident = Guid.CreateVersion7();
        var executionKey = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        await using var owner = await OwnerScopeAsync(world);
        await InsertOwnRunIncidentAsync(
            owner, world, projectId, run, caseId, revisionId, executionKey, attempt, incident,
            createdAt ?? RetrievalBase);
        (await owner.ExecuteAsync(
            """
            update public.incident i
               set error_text = 'Timeout waiting for the save button',
                   error_text_truncated = false,
                   error_class = @error_class,
                   locator_strategy = 'css',
                   old_locator = '#save-button',
                   old_locator_name = null,
                   locator_action = 'click',
                   suite_revision_id = r.suite_revision_id,
                   environment_revision_id = r.environment_revision_id,
                   redaction_report_hash = 'sha256:' || repeat('a', 64),
                   context_missing = '[]'::jsonb,
                   content_hash = 'sha256:' || repeat('b', 64),
                   fingerprint = @fingerprint,
                   fingerprint_version = 'fp1'
              from public.run r
             where r.org_id = @org_id and r.id = i.run_id and i.org_id = @org_id and i.id = @id
            """,
            ("error_class", errorClass), ("fingerprint", fingerprint), ("org_id", world.Org), ("id", incident))).ShouldBe(1);
        await owner.CommitAsync();
        return incident;
    }

    private static async Task InsertOwnRunIncidentAsync(
        TenantScope owner, World world, Guid projectId, Guid run, Guid caseId, Guid revisionId,
        string executionKey, Guid attempt, Guid incident, DateTimeOffset createdAt)
    {
        (await owner.ExecuteAsync(
            """
            insert into public.planned_execution
              (id, org_id, run_id, execution_key, case_revision_id, variant_hash, target_env, shard_id, required)
            values (@id, @org_id, @run_id, @execution_key, @case_revision_id, @variant_hash, 'staging', 'shard-1', true)
            """,
            ("id", Guid.CreateVersion7()), ("org_id", world.Org), ("run_id", run), ("execution_key", executionKey),
            ("case_revision_id", revisionId), ("variant_hash", "sha256:" + new string('c', 64)))).ShouldBe(1);
        (await owner.ExecuteAsync(
            """
            insert into public.case_attempt
              (id, org_id, run_id, execution_key, case_id, attempt_no, raw_status, normalized_status)
            values (@id, @org_id, @run_id, @execution_key, @case_id, 1, 'failed', 'failed')
            """,
            ("id", attempt), ("org_id", world.Org), ("run_id", run), ("execution_key", executionKey),
            ("case_id", caseId))).ShouldBe(1);
        (await owner.ExecuteAsync(
            """
            insert into public.incident
              (id, org_id, project_id, run_id, attempt_id, case_id, case_revision_id, execution_key, engine, created_at)
            values (@id, @org_id, @project_id, @run_id, @attempt_id, @case_id, @case_revision_id, @execution_key,
                    'playwright', @created_at)
            """,
            ("id", incident), ("org_id", world.Org), ("project_id", projectId), ("run_id", run),
            ("attempt_id", attempt), ("case_id", caseId), ("case_revision_id", revisionId),
            ("execution_key", executionKey), ("created_at", createdAt))).ShouldBe(1);
    }

    private async Task<Guid> InsertCapturedAsync(
        World world, Guid runId, Guid projectId, int index, Guid attemptId, string fingerprint, string errorClass,
        string? oldLocator, string? oldLocatorName, string? errorText, string engine, DateTimeOffset? createdAt)
    {
        var execution = world.Plan.Executions[index];
        var incident = Guid.CreateVersion7();
        var strategy = oldLocatorName is not null ? "role" : oldLocator is not null ? "css" : null;
        await using var owner = await OwnerScopeAsync(world);
        (await owner.ExecuteAsync(
            """
            insert into public.incident
              (id, org_id, project_id, run_id, attempt_id, case_id, case_revision_id, execution_key, engine, created_at)
            values (@id, @org_id, @project_id, @run_id, @attempt_id, @case_id, @case_revision_id, @execution_key,
                    @engine, @created_at)
            """,
            ("id", incident), ("org_id", world.Org), ("project_id", projectId), ("run_id", runId),
            ("attempt_id", attemptId), ("case_id", execution.CaseId), ("case_revision_id", execution.CaseRevisionId),
            ("execution_key", execution.ExecutionKey), ("engine", engine),
            ("created_at", createdAt ?? RetrievalBase.AddSeconds(index)))).ShouldBe(1);
        (await owner.ExecuteAsync(
            """
            update public.incident i
               set error_text = @error_text::text,
                   error_text_truncated = @truncated::boolean,
                   error_class = @error_class::text,
                   locator_strategy = @locator_strategy::text,
                   old_locator = @old_locator::text,
                   old_locator_name = @old_locator_name::text,
                   locator_action = @locator_action::text,
                   suite_revision_id = r.suite_revision_id,
                   environment_revision_id = r.environment_revision_id,
                   redaction_report_hash = 'sha256:' || repeat('a', 64),
                   context_missing = '[]'::jsonb,
                   content_hash = 'sha256:' || repeat('b', 64),
                   fingerprint = @fingerprint,
                   fingerprint_version = 'fp1'
              from public.run r
             where r.org_id = @org_id and r.id = i.run_id and i.org_id = @org_id and i.id = @id
            """,
            ("error_text", (object?)errorText ?? DBNull.Value),
            ("truncated", errorText is null ? (object)DBNull.Value : false),
            ("error_class", errorClass),
            ("locator_strategy", (object?)strategy ?? DBNull.Value),
            ("old_locator", (object?)oldLocator ?? DBNull.Value),
            ("old_locator_name", (object?)oldLocatorName ?? DBNull.Value),
            ("locator_action", oldLocator is null ? (object)DBNull.Value : "click"),
            ("fingerprint", fingerprint), ("org_id", world.Org), ("id", incident))).ShouldBe(1);
        await owner.CommitAsync();
        return incident;
    }

    private static async Task<IReadOnlyList<RetrievedIncident>> RetrieveAsync(World world, Guid incidentId, int k)
    {
        await using var caller = await ContractScope.BeginAsync(world.Api, world.Org);
        var results = await caller.Resolve<IRetrievalQuery>().FindAsync(world.Project, incidentId, k, Ct);
        await caller.CommitAsync();
        return results;
    }

    private async Task<string> ExplainRetrievalAsAppAsync(
        World world, string sql, params (string Name, object Value)[] parameters)
    {
        await using var scope = await TenantScope.BeginAsync(fixture.AppConnectionString(world.Database), world.Org);
        var plan = await scope.ScalarAsync<string>(
            "explain (format json) " + sql, [("org_id", world.Org), .. parameters]);
        TestContext.Current.TestOutputHelper?.WriteLine(plan);
        return plan;
    }

    private static List<string> RetrievalStatements(IReadOnlyList<string> statements) =>
        [.. statements.Where(statement => !statement.Contains("set_config", StringComparison.Ordinal)
            && !statement.Contains("platform_setting_effective", StringComparison.Ordinal)
            && statement != "listen evidgate_platform_setting")];

    private static string Join(IEnumerable<string> statements) => string.Join(" | ", statements);
}
