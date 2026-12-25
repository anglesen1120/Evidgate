using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

public sealed partial class RunCreationTests
{
    private const string UnknownHash = "sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    /// <summary>One script of a project with its content hash; only <paramref name="approved"/> creates a revision.</summary>
    internal sealed record SeededScript(Guid Project, Guid Script, string Hash, string Content);

    /// <summary>A create with <c>origin</c> and <c>script_revisions</c> stores the origin, pins and pending rows, and answers the same shape.</summary>
    [Fact]
    public async Task CreateRun_WithOriginAndScriptPins_StoresPinsPendingAndOrigin_AndKeepsTheAnswerShape()
    {
        await using var world = await StartAsync(_fixture, hosts: _hosts);
        var first = await SeedScriptAsync(world, approved: true);
        var second = await SeedScriptAsync(world, approved: true);
        var pins = $$"""[{"script_id":"{{first.Script:D}}","content_hash":"{{first.Hash}}"},{"script_id":"{{second.Script:D}}","content_hash":"{{second.Hash}}"}]""";

        var plain = await CreateRunAsync(world, RunBody(world.ManifestId));
        plain.Status.ShouldBe(HttpStatusCode.Created, plain.ErrorMessage);
        (await ScalarAsync<string>(world, "select origin from public.run where id = @id", ("id", plain.Id("run_id"))))
            .ShouldBe("unknown");
        foreach (var table in new[] { "script_run_pin", "script_run_pending" })
        {
            (await ScalarAsync<long>(
                world, $"select count(*) from public.{table} where org_id = @org and run_id = @run",
                ("org", world.Org), ("run", plain.Id("run_id")))).ShouldBe(0);
        }

        var body = $$"""{"manifest_id":"{{world.ManifestId}}","origin":"ci","script_revisions":{{pins}}}""";
        var answer = await CreateRunAsync(world, body);

        answer.Status.ShouldBe(HttpStatusCode.Created, answer.ErrorMessage);
        answer.Body.EnumerateObject().Select(member => member.Name).OrderBy(name => name, StringComparer.Ordinal)
            .ShouldBe([.. plain.Body.EnumerateObject().Select(member => member.Name).OrderBy(name => name, StringComparer.Ordinal)]);
        var run = answer.Id("run_id");
        (await ScalarAsync<string>(world, "select origin from public.run where id = @id", ("id", run))).ShouldBe("ci");
        var stored = await ColumnAsync(
            world,
            "select script_id::text || '|' || content_hash from public.script_run_pin where org_id = @org and run_id = @run order by script_id",
            ("org", world.Org),
            ("run", run));
        stored.OrderBy(row => row, StringComparer.Ordinal).ShouldBe(
            new[] { $"{first.Script:D}|{first.Hash}", $"{second.Script:D}|{second.Hash}" }.OrderBy(row => row, StringComparer.Ordinal));
        (await ScalarAsync<long>(
            world,
            "select count(*) from public.script_run_pending where org_id = @org and run_id = @run",
            ("org", world.Org),
            ("run", run))).ShouldBe(2);
        (await ScalarAsync<long>(
            world,
            "select count(*) from public.usage_ledger_entry where org_id = @org",
            ("org", world.Org))).ShouldBe(0);

        var local = await CreateRunAsync(
            world,
            $$"""{"manifest_id":"{{world.ManifestId}}","origin":"local"}""");
        local.Status.ShouldBe(HttpStatusCode.Created, local.ErrorMessage);
        (await ScalarAsync<string>(world, "select origin from public.run where id = @id", ("id", local.Id("run_id")))).ShouldBe("local");
    }

    /// <summary>Each malformed or unverifiable pin is a 422 with its design reason and writes no run, pin, pending or usage.</summary>
    [Fact]
    public async Task CreateRun_ScriptPinRefusals_Are422AndPersistNothing()
    {
        await using var world = await StartAsync(_fixture, hosts: _hosts);
        var unapproved = await SeedScriptAsync(world, approved: false);
        var approved = await SeedScriptAsync(world, approved: true);
        var otherProject = await SeedOtherProjectAsync(world);
        var otherProjectScript = await SeedScriptAsync(world, approved: true, project: otherProject);
        var otherOrg = Guid.CreateVersion7();
        await ExecuteAsync(world, "insert into public.organization (id, name, slug) values (@id, 'Other', @slug)", ("id", otherOrg), ("slug", $"o-{otherOrg:N}"[..20]));
        var otherOrgProject = await InsertProjectAsync(world, otherOrg);
        var otherOrgScript = await SeedScriptAsync(world, approved: true, project: otherOrgProject, org: otherOrg);

        var many = "[" + string.Join(",", Enumerable.Repeat(
            $$"""{"script_id":"{{Guid.CreateVersion7():D}}","content_hash":"{{UnknownHash}}"}""", 201)) + "]";
        var cases = new (string Body, string Path, string Reason)[]
        {
            ($$"""{"manifest_id":"{{world.ManifestId}}","script_revisions":[{"script_id":"{{unapproved.Script:D}}","content_hash":"{{unapproved.Hash}}"}]}""",
                "/script_revisions/0", "script_revision_not_approved"),
            ($$"""{"manifest_id":"{{world.ManifestId}}","script_revisions":[{"script_id":"{{unapproved.Script:D}}","content_hash":"{{UnknownHash}}"}]}""",
                "/script_revisions/0", "script_revision_not_approved"),
            ($$"""{"manifest_id":"{{world.ManifestId}}","script_revisions":[{"script_id":"{{approved.Script:D}}","content_hash":"{{UnknownHash}}"}]}""",
                "/script_revisions/0", "script_revision_hash_mismatch"),
            ($$"""{"manifest_id":"{{world.ManifestId}}","script_revisions":[{"script_id":"{{otherProjectScript.Script:D}}","content_hash":"{{otherProjectScript.Hash}}"}]}""",
                "/script_revisions/0", "script_revision_not_approved"),
            ($$"""{"manifest_id":"{{world.ManifestId}}","script_revisions":[{"script_id":"{{otherOrgScript.Script:D}}","content_hash":"{{otherOrgScript.Hash}}"}]}""",
                "/script_revisions/0", "script_revision_not_approved"),
            ($$"""{"manifest_id":"{{world.ManifestId}}","script_revisions":[{"script_id":"{{approved.Script:D}}","content_hash":"{{approved.Hash}}"},{"script_id":"{{approved.Script:D}}","content_hash":"{{approved.Hash}}"}]}""",
                "/script_revisions/1/script_id", "invalid_value"),
            ($$"""{"manifest_id":"{{world.ManifestId}}","script_revisions":[{"script_id":"{{approved.Script:D}}","content_hash":"sha256:XYZ"}]}""",
                "/script_revisions/0/content_hash", "invalid_value"),
            ($$"""{"manifest_id":"{{world.ManifestId}}","script_revisions":[{"script_id":"{{approved.Script:D}}"}]}""",
                "/script_revisions/0/content_hash", "required"),
            ("""{"manifest_id":"00000000-0000-8000-8000-000000000000","script_revisions":[{"content_hash":"sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}]}""",
                "/script_revisions/0/script_id", "required"),
            ($$"""{"manifest_id":"{{world.ManifestId}}","script_revisions":[{"script_id":"{{approved.Script:D}}","content_hash":"{{approved.Hash}}","extra":1}]}""",
                "/script_revisions/0/extra", "additional_properties"),
            ($$"""{"manifest_id":"{{world.ManifestId}}","script_revisions":"none"}""", "/script_revisions", "invalid_value"),
            ($$"""{"manifest_id":"{{world.ManifestId}}","script_revisions":{{many}}}""", "/script_revisions", "invalid_value"),
            ($$"""{"manifest_id":"{{world.ManifestId}}","origin":"unknown"}""", "/origin", "invalid_value"),
            ($$"""{"manifest_id":"{{world.ManifestId}}","origin":"CI"}""", "/origin", "invalid_value"),
            ($$"""{"manifest_id":"{{world.ManifestId}}","origin":5}""", "/origin", "invalid_value"),
            ($$"""{"manifest_id":"{{world.ManifestId}}","origin":null}""", "/origin", "invalid_value"),
        };

        foreach (var (body, path, reason) in cases)
        {
            var answer = await CreateRunAsync(world, body);
            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, $"{path}: {answer.ErrorMessage}");
            answer.ErrorCode.ShouldBe("request_invalid", path);
            Details(answer).ShouldContain(
                detail => detail.GetProperty("path").GetString() == path && detail.GetProperty("reason").GetString() == reason,
                $"{path} => {answer.Body.GetRawText()}");
            await AssertNoRunRowsAsync(world);
            (await ScalarAsync<long>(world, "select count(*) from public.script_run_pin where org_id = @org", ("org", world.Org))).ShouldBe(0);
            (await ScalarAsync<long>(world, "select count(*) from public.script_run_pending where org_id = @org", ("org", world.Org))).ShouldBe(0);
            (await ScalarAsync<long>(world, "select count(*) from public.usage_ledger_entry where org_id = @org", ("org", world.Org))).ShouldBe(0);
        }
    }

    /// <summary>A retired script keeps its approved revision, so a pin of it is accepted.</summary>
    [Fact]
    public async Task CreateRun_PinOfRetiredScript_IsAccepted()
    {
        await using var world = await StartAsync(_fixture, hosts: _hosts);
        var retired = await SeedScriptAsync(world, approved: true);
        foreach (var sql in new[]
        {
            "update public.generated_script set state = 'active' where id = @id",
            "update public.generated_script set state = 'flaky' where id = @id",
            "update public.generated_script set state = 'retired', retire_reason = 'withdrawn' where id = @id",
        })
        {
            await ExecuteAsync(world, sql, ("id", retired.Script));
        }

        var answer = await CreateRunAsync(
            world,
            $$"""{"manifest_id":"{{world.ManifestId}}","origin":"ci","script_revisions":[{"script_id":"{{retired.Script:D}}","content_hash":"{{retired.Hash}}"}]}""");

        answer.Status.ShouldBe(HttpStatusCode.Created, answer.ErrorMessage);
        (await ScalarAsync<long>(
            world,
            "select count(*) from public.script_run_pin where org_id = @org and run_id = @run",
            ("org", world.Org),
            ("run", answer.Id("run_id")))).ShouldBe(1);
    }

    /// <summary>A rerun copies its parent's origin and pins, whatever was approved since and whichever subset it replays.</summary>
    [Fact]
    public async Task Rerun_CopiesOriginAndPins_ForFullAndFailedSubset()
    {
        await using var world = await StartAsync(_fixture, hosts: _hosts);
        var first = await SeedScriptAsync(world, approved: true);
        var second = await SeedScriptAsync(world, approved: true);
        var parent = await CreateRunAsync(
            world,
            $$"""{"manifest_id":"{{world.ManifestId}}","origin":"ci","script_revisions":[{"script_id":"{{first.Script:D}}","content_hash":"{{first.Hash}}"},{"script_id":"{{second.Script:D}}","content_hash":"{{second.Hash}}"}]}""");
        parent.Status.ShouldBe(HttpStatusCode.Created, parent.ErrorMessage);
        var parentRun = parent.Id("run_id");

        await InsertOneFailedAttemptAsync(world, parentRun);
        await PointAtRevisionAsync(world, parentRun, await AddEvidenceRevisionAsync(world, parentRun));

        foreach (var scope in new[] { "full", "failed_subset" })
        {
            var child = await RerunAsync(world, parentRun, $$"""{"rerun_scope":"{{scope}}"}""");
            child.Status.ShouldBe(HttpStatusCode.Created, $"{scope}: {child.ErrorMessage}");
            var childRun = child.Id("run_id");
            (await ScalarAsync<string>(world, "select origin from public.run where id = @id", ("id", childRun))).ShouldBe("ci", scope);
            var pins = await ColumnAsync(
                world,
                "select script_id::text || '|' || content_hash from public.script_run_pin where org_id = @org and run_id = @run order by script_id",
                ("org", world.Org),
                ("run", childRun));
            pins.OrderBy(row => row, StringComparer.Ordinal).ShouldBe(
                new[] { $"{first.Script:D}|{first.Hash}", $"{second.Script:D}|{second.Hash}" }.OrderBy(row => row, StringComparer.Ordinal));
            (await ScalarAsync<long>(
                world,
                "select count(*) from public.script_run_pending where org_id = @org and run_id = @run",
                ("org", world.Org),
                ("run", childRun))).ShouldBe(2, scope);
        }
    }

    /// <summary>A newer approval leaves the parent run's pin, pending row and evidence untouched; its rerun copies the parent pin.</summary>
    [Fact]
    public async Task NewerApproval_LeavesParentPinPendingAndRerunUnchanged()
    {
        await using var world = await StartAsync(_fixture, hosts: _hosts);
        var first = await SeedScriptAsync(world, approved: true);
        var parent = await CreateRunAsync(
            world,
            $$"""{"manifest_id":"{{world.ManifestId}}","origin":"ci","script_revisions":[{"script_id":"{{first.Script:D}}","content_hash":"{{first.Hash}}"}]}""");
        parent.Status.ShouldBe(HttpStatusCode.Created, parent.ErrorMessage);
        var parentRun = parent.Id("run_id");
        await InsertOneFailedAttemptAsync(world, parentRun);
        await PointAtRevisionAsync(world, parentRun, await AddEvidenceRevisionAsync(world, parentRun));

        var newer = await SeedNewerApprovalAsync(world, first);
        await AssertPinAndPendingAsync(world, parentRun, first);
        (await ScalarAsync<long>(
            world,
            "select count(*) from public.generated_script_run where org_id = @org and run_id = @run",
            ("org", world.Org), ("run", parentRun))).ShouldBe(0);

        var child = await RerunAsync(world, parentRun, """{"rerun_scope":"full"}""");
        child.Status.ShouldBe(HttpStatusCode.Created, child.ErrorMessage);
        await AssertPinAndPendingAsync(world, child.Id("run_id"), first);
        (await ScalarAsync<long>(
            world,
            "select count(*) from public.script_run_pin where org_id = @org and run_id = @run and script_id = @newer",
            ("org", world.Org), ("run", child.Id("run_id")), ("newer", newer))).ShouldBe(0);
    }

    private async Task<Guid> SeedNewerApprovalAsync(World world, SeededScript first)
    {
        var scriptId = Guid.CreateVersion7();
        var content = $"// evidgate.script: {scriptId:D}\nimport {{ test }} from '@playwright/test';\n";
        var hash = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
        await ExecuteAsync(world, """
            insert into public.generated_script
              (id, org_id, project_id, manual_test_case_id, manual_case_version_no, test_case_id, environment_name,
               environment_url_hash, state, content, content_hash, lint_state, bound_count, unbound_count,
               not_applicable_count, created_by)
            select @id, org_id, project_id, manual_test_case_id, manual_case_version_no, test_case_id, environment_name,
                   environment_url_hash, 'draft', @content, @hash, lint_state, bound_count, unbound_count,
                   not_applicable_count, created_by
              from public.generated_script where id = @first
            """,
            ("id", scriptId), ("content", content), ("hash", hash), ("first", first.Script));
        await ExecuteAsync(world, """
            insert into public.script_revision
              (id, org_id, project_id, script_id, manual_test_case_id, manual_case_version_no, test_case_id,
               content, content_hash, lint_state, approved_by)
            select @id, org_id, project_id, @script, manual_test_case_id, manual_case_version_no, test_case_id,
                   @content, @hash, lint_state, created_by
              from public.generated_script where id = @script
            """,
            ("id", Guid.CreateVersion7()), ("script", scriptId), ("content", content), ("hash", hash));
        return scriptId;
    }

    private async Task AssertPinAndPendingAsync(World world, Guid runId, SeededScript script)
    {
        (await ColumnAsync(
            world,
            "select script_id::text || '|' || content_hash from public.script_run_pin where org_id = @org and run_id = @run",
            ("org", world.Org), ("run", runId))).ShouldBe([$"{script.Script:D}|{script.Hash}"]);
        (await ColumnAsync(
            world,
            "select script_id::text from public.script_run_pending where org_id = @org and run_id = @run",
            ("org", world.Org), ("run", runId))).ShouldBe([script.Script.ToString()]);
    }

    // ------------------------------------------------------------------ helpers

    private static Task<ApiAnswer> RerunAsync(World world, Guid parentRunId, string body) =>
        world.Client.SendAsync(HttpMethod.Post, $"/v1/runs/{parentRunId:D}/rerun", world.Admin, JsonSerializer.Deserialize<JsonElement>(body), NewKey());

    internal async Task ExecuteAsync(World world, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = await _fixture.OpenSuperuserAsync(world.Database);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    internal async Task<T> ScalarAsync<T>(World world, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = await _fixture.OpenSuperuserAsync(world.Database);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (T)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    private async Task<List<string>> ColumnAsync(World world, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = await _fixture.OpenSuperuserAsync(world.Database);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var values = new List<string>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            values.Add(reader.GetString(0));
        }

        return values;
    }

    internal async Task<Guid> InsertProjectAsync(World world, Guid org)
    {
        var project = Guid.CreateVersion7();
        await ExecuteAsync(
            world,
            "insert into public.project (id, org_id, name, slug) values (@id, @org, 'Other', @slug)",
            ("id", project),
            ("org", org),
            ("slug", $"p-{project:N}"[..18]));
        return project;
    }

    internal async Task<Guid> SeedOtherProjectAsync(World world)
    {
        var project = await InsertProjectAsync(world, world.Org);
        var suite = Guid.CreateVersion7();
        var suiteRevision = Guid.CreateVersion7();
        var environment = Guid.CreateVersion7();
        var environmentRevision = Guid.CreateVersion7();
        var manifest = Guid.CreateVersion7();
        const string Hash = "sha256:" + "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc";
        await ExecuteAsync(world, "insert into public.suite (id, org_id, project_id, name, slug) values (@id, @org, @project, 'Other', @slug)",
            ("id", suite), ("org", world.Org), ("project", project), ("slug", $"s-{suite:N}"[..18]));
        await ExecuteAsync(world,
            "insert into public.suite_revision (id, org_id, suite_id, revision_no, revision_hash, shard_strategy, retry_policy) " +
            "values (@id, @org, @suite, 1, @hash, '{}'::jsonb, '{}'::jsonb)",
            ("id", suiteRevision), ("org", world.Org), ("suite", suite), ("hash", Hash));
        await ExecuteAsync(world, "insert into public.environment (id, org_id, project_id, environment_key, name) values (@id, @org, @project, 'staging', 'Staging')",
            ("id", environment), ("org", world.Org), ("project", project));
        await ExecuteAsync(world,
            "insert into public.environment_revision (id, org_id, project_id, environment_id, revision_no, base_urls, dependency_versions, revision_hash, created_by) " +
            "values (@id, @org, @project, @environment, 1, '{}'::jsonb, '{}'::jsonb, @hash, 'test')",
            ("id", environmentRevision), ("org", world.Org), ("project", project), ("environment", environment), ("hash", Hash));
        await ExecuteAsync(world,
            "insert into public.manifest (id, org_id, project_id, manifest_hash, schema_version, suite_revision_id, environment_revision_id, " +
            "shard_plan, matrix, env_needs, planned_count, document, verified_by) " +
            "values (@id, @org, @project, @hash, 1, @suite_revision, @environment_revision, '{}'::jsonb, '{}'::jsonb, '{}'::jsonb, 0, '{}'::jsonb, 'test')",
            ("id", manifest), ("org", world.Org), ("project", project), ("hash", Hash),
            ("suite_revision", suiteRevision), ("environment_revision", environmentRevision));
        return project;
    }

    internal async Task<SeededScript> SeedScriptAsync(
        World world,
        bool approved,
        Guid? project = null,
        Guid? org = null,
        bool linkTestCase = true)
    {
        var orgId = org ?? world.Org;
        var projectId = project ?? world.Project;
        var scriptId = Guid.CreateVersion7();
        var content = $"// evidgate.script: {scriptId:D}\nimport {{ expect, test }} from '@playwright/test';\n";
        var hash = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
        Guid? testCaseId = null;
        if (linkTestCase && orgId == world.Org && projectId == world.Project)
        {
            testCaseId = await ScalarAsync<Guid>(
                world,
                "select case_id from public.test_revision where id = @id",
                ("id", world.Cases[0]));
        }

        Guid member;
        if (await ScalarAsync<long>(
                world,
                "select count(*) from public.membership where org_id = @org and user_id = @user",
                ("org", orgId),
                ("user", world.User)) > 0)
        {
            member = await ScalarAsync<Guid>(
                world,
                "select id from public.membership where org_id = @org and user_id = @user limit 1",
                ("org", orgId),
                ("user", world.User));
        }
        else
        {
            member = Guid.CreateVersion7();
            await ExecuteAsync(
                world,
                "insert into public.membership (id, org_id, invited_email) values (@id, @org, @email)",
                ("id", member),
                ("org", orgId),
                ("email", $"m-{member:N}@example.test"));
        }

        var node = Guid.CreateVersion7();
        var item = Guid.CreateVersion7();
        var manual = Guid.CreateVersion7();
        await ExecuteAsync(world, "insert into public.feature_node (id, org_id, project_id, parent_id, kind, title, position) values (@id, @org, @project, null, 'module', 'Node', @position)",
            ("id", node), ("org", orgId), ("project", projectId), ("position", Interlocked.Increment(ref _caseNumber)));
        await ExecuteAsync(world,
            "insert into public.checklist_item (id, org_id, project_id, feature_node_id, title, priority, state, source, position) " +
            "values (@id, @org, @project, @node, 'Item', 'high', 'active', 'manual', 0)",
            ("id", item), ("org", orgId), ("project", projectId), ("node", node));
        await ExecuteAsync(world,
            "insert into public.manual_test_case (id, org_id, project_id, checklist_item_id, code, title, steps, priority, state, source) " +
            "values (@id, @org, @project, @item, @code, 'Case', '{}'::jsonb, 'high', 'approved', 'manual')",
            ("id", manual), ("org", orgId), ("project", projectId), ("item", item),
            ("code", $"SC-{Interlocked.Increment(ref _caseNumber):D4}"));
        await ExecuteAsync(world,
            "insert into public.generated_script (id, org_id, project_id, manual_test_case_id, manual_case_version_no, test_case_id, environment_name, " +
            "environment_url_hash, state, content, content_hash, lint_state, bound_count, unbound_count, not_applicable_count, created_by) " +
            "values (@id, @org, @project, @case, 1, @test_case, 'staging', @hash, 'draft', @content, @hash, 'unavailable', 1, 0, 0, @member)",
            ("id", scriptId), ("org", orgId), ("project", projectId), ("case", manual),
            ("test_case", (object?)testCaseId ?? DBNull.Value),
            ("hash", hash), ("content", content), ("member", member));
        if (approved)
        {
            await ExecuteAsync(world,
                "insert into public.script_revision (id, org_id, project_id, script_id, manual_test_case_id, manual_case_version_no, test_case_id, " +
                "content, content_hash, lint_state, approved_by) " +
                "values (@id, @org, @project, @script, @case, 1, @test_case, @content, @hash, 'unavailable', @member)",
                ("id", Guid.CreateVersion7()), ("org", orgId), ("project", projectId), ("script", scriptId), ("case", manual),
                ("test_case", (object?)testCaseId ?? DBNull.Value), ("content", content), ("hash", hash), ("member", member));
        }

        return new SeededScript(projectId, scriptId, hash, content);
    }

    private static int _caseNumber;

    private Task InsertOneFailedAttemptAsync(World world, Guid runId) =>
        ExecuteAsync(
            world,
            """
            insert into public.case_attempt
              (id, org_id, run_id, execution_key, case_id, attempt_no, raw_status, normalized_status)
            select gen_random_uuid(), pe.org_id, pe.run_id, pe.execution_key, tr.case_id, 1, 'failed', 'failed'
              from public.planned_execution pe
              join public.test_revision tr on tr.org_id = pe.org_id and tr.id = pe.case_revision_id
             where pe.org_id = @org and pe.run_id = @run
             order by pe.execution_key
             limit 1
            """,
            ("org", world.Org),
            ("run", runId));

    private async Task<Guid> AddEvidenceRevisionAsync(World world, Guid runId)
    {
        var revision = Guid.CreateVersion7();
        await ExecuteAsync(
            world,
            """
            insert into public.evidence_revision
              (id, org_id, run_id, revision_no, completeness, missing, outcome, event_watermark, manifest_hash)
            select @rev, r.org_id, r.id,
                   coalesce((select max(er.revision_no) from public.evidence_revision er
                              where er.org_id = r.org_id and er.run_id = r.id), 0) + 1,
                   'complete', '{}', 'has_failures', 0, m.manifest_hash
              from public.run r
              join public.manifest m on m.org_id = r.org_id and m.id = r.manifest_id
             where r.org_id = @org and r.id = @run
            """,
            ("rev", revision),
            ("org", world.Org),
            ("run", runId));
        return revision;
    }

    private Task PointAtRevisionAsync(World world, Guid runId, Guid revision) =>
        ExecuteAsync(
            world,
            "update public.run set current_evidence_revision_id = @rev where org_id = @org and id = @run",
            ("rev", revision),
            ("org", world.Org),
            ("run", runId));
}
