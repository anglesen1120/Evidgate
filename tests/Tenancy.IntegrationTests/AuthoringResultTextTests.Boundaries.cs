using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Evidgate.Modules.Healing.Contracts;
using Npgsql;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>Refusals, isolation, replay and stored-row rules of the result text routes beyond the main path.</summary>
public sealed partial class AuthoringResultTextTests
{
    [Fact]
    public async Task Start_ForeignAndSiblingIds_ReadLikeUnknownIds_AndWriteNothing()
    {
        await using var world = await SeedResultWorldAsync();
        var run = world.Run;
        var tenant = ReportTenant.Of(run);
        var sibling = new ReportTenant(run.SiblingProject, run.SiblingEnvironmentRevision);
        var siblingRelease = await ReleaseReportSeed.SeedReleaseAsync(run, sibling, "v-sibling", ["api"]);
        var siblingPolicy = await ReleaseReportSeed.SeedPolicyAsync(run, run.SiblingProject);
        var siblingRun = await ReleaseReportSeed.SeedRunAsync(run, sibling, "sibling", 2, ["failed", "failed"]);
        await ReleaseReportSeed.SeedDecisionAsync(
            run, siblingRelease, siblingPolicy, "FAIL", ["component_failed"],
            [StoredComponent.Judged("api", siblingRun, "FAIL", "execution_failed")], DateTimeOffset.UtcNow);

        // Another organization's foreign release gets a stored decision and its foreign run a failed attempt, so
        // neither would answer with a missing-row refusal if the tenant or project filter were lost.
        var foreignPolicy = Guid.CreateVersion7();
        var foreignDecision = Guid.CreateVersion7();
        await run.ExecuteAsync($$"""
            insert into public.policy_revision (id, org_id, project_id, revision_no, hash, body, created_by)
            values ('{{foreignPolicy:D}}', '{{run.ForeignOrg:D}}', '{{run.ForeignProject:D}}', 1,
                    'sha256:' || repeat('b', 64), '{}'::jsonb, '{{Guid.CreateVersion7():D}}');
            insert into public.release_decision
                (id, org_id, release_id, policy_revision_id, component_evaluations, completeness, decision, reasons,
                 inputs_hash, manual_inputs, manual_inputs_hash, created_at)
            values ('{{foreignDecision:D}}', '{{run.ForeignOrg:D}}', '{{run.ForeignRelease:D}}', '{{foreignPolicy:D}}',
                    '[]'::jsonb, 'incomplete', 'FAIL', array['component_failed'],
                    'sha256:' || repeat('c', 64), null, null, now());
            """);
        var foreignRun = await SeedForeignFailedRunAsync(world);

        var unknownRelease = await PostAsync(world, SummaryBody(Guid.CreateVersion7()));
        var siblingSummary = await PostAsync(world, SummaryBody(siblingRelease));
        var foreignSummary = await PostAsync(world, SummaryBody(run.ForeignRelease));
        foreach (var answer in new[] { unknownRelease, siblingSummary, foreignSummary })
        {
            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
            ReasonOf(answer).ShouldBe("release_not_found");
            ErrorJson(answer).ShouldBe(ErrorJson(unknownRelease));
        }

        var unknownRun = await PostAsync(world, TriageBody(Guid.CreateVersion7()));
        var siblingTriage = await PostAsync(world, TriageBody(siblingRun.RunId));
        var foreignTriage = await PostAsync(world, TriageBody(foreignRun));
        foreach (var answer in new[] { unknownRun, siblingTriage, foreignTriage })
        {
            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
            ReasonOf(answer).ShouldBe("run_not_found");
            ErrorJson(answer).ShouldBe(ErrorJson(unknownRun));
        }

        (await GenerationCountAsync(world)).ShouldBe(0);
        world.Spy.InvokeCalls.ShouldBe(0);

        var id = await GenerateAsync(world, "release_summary");
        var admin = run.As(run.Admin);
        var unknown = await GetAsync(world, Guid.CreateVersion7());
        var siblingRead = await run.Client.SendAsync(
            HttpMethod.Get, $"/v1/projects/{run.SiblingProject:D}/authoring/generations/{id:D}", admin);
        var foreignRead = await run.Client.SendAsync(
            HttpMethod.Get, $"/v1/projects/{run.ForeignProject:D}/authoring/generations/{id:D}", admin);
        unknown.Status.ShouldBe(HttpStatusCode.NotFound);
        siblingRead.Status.ShouldBe(HttpStatusCode.NotFound);
        ErrorJson(siblingRead).ShouldBe(ErrorJson(unknown));
        foreignRead.Status.ShouldNotBe(HttpStatusCode.OK);
        foreignRead.Body.GetRawText().ShouldNotContain(SummaryAnswer);
    }

    [Fact]
    public async Task Start_OtherActions_RefuseResultMembersAndWriteNothing()
    {
        await using var world = await SeedResultWorldAsync();
        var run = world.Run;
        (Dictionary<string, object?> Body, string Path)[] cases =
        [
            (new() { ["action"] = "rebuild", ["release_id"] = world.Release }, "/release_id"),
            (new() { ["action"] = "rebuild", ["run_id"] = world.Web.RunId }, "/run_id"),
            (new() { ["action"] = "translate", ["release_id"] = world.Release }, "/release_id"),
            (new() { ["action"] = "translate", ["run_id"] = world.Web.RunId, ["evidence_revision"] = 2 }, "/run_id"),
            (new() { ["action"] = "checklist", ["run_id"] = world.Web.RunId }, "/run_id"),
            (new() { ["action"] = "test_case", ["release_id"] = world.Release }, "/release_id"),
            (new() { ["action"] = "failure_triage", ["run_id"] = world.Web.RunId, ["release_id"] = world.Release },
                "/release_id"),
            (new() { ["action"] = "release_summary", ["release_id"] = world.Release, ["evidence_revision"] = 2 },
                "/evidence_revision"),
        ];
        foreach (var (body, path) in cases)
        {
            var refused = await PostAsync(world, body);
            var spelled = JsonSerializer.Serialize(body);
            refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, spelled);
            ReasonOf(refused).ShouldBe("not_supported", spelled);
            DetailPath(refused).ShouldBe(path, spelled);
        }

        (await GenerationCountAsync(world)).ShouldBe(0);
        world.Spy.InvokeCalls.ShouldBe(0);
        (await PostAsync(world, SummaryBody(world.Release))).Status.ShouldBe(HttpStatusCode.Accepted);
    }

    [Fact]
    public async Task StoredText_HoldsNoPrivilegeForOperatorOrScheduler_AndAResultRunCannotBeAccepted()
    {
        await using var world = await SeedResultWorldAsync();
        var id = await GenerateAsync(world, "release_summary");
        var app = Fixture.AppConnectionString(world.Run.Database);
        var owner = Fixture.OwnerConnectionString(world.Run.Database);
        var update = $"update public.authoring_result_text set statements = statements where id = '{id:D}'";

        foreach (var role in new[] { "evidgate_operator", "evidgate_worker_sched" })
        {
            foreach (var privilege in new[] { "SELECT", "INSERT", "UPDATE", "DELETE" })
            {
                (await Fixture.ScalarAsync<bool>(world.Run.Database,
                    $"select has_table_privilege('{role}', 'public.authoring_result_text', '{privilege}')"))
                    .ShouldBeFalse($"{role} holds no {privilege} on stored result text");
            }

            (await RefusalAsRoleAsync(owner, role, update)).ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        }

        (await Fixture.ScalarAsync<bool>(world.Run.Database,
            "select has_table_privilege('evidgate_app', 'public.authoring_result_text', 'SELECT')")).ShouldBeTrue();
        foreach (var privilege in new[] { "UPDATE", "DELETE" })
        {
            (await Fixture.ScalarAsync<bool>(world.Run.Database,
                $"select has_table_privilege('evidgate_app', 'public.authoring_result_text', '{privilege}')"))
                .ShouldBeFalse();
        }

        // A result run is a stored answer, not a draft: accepting it is refused by the table itself.
        var accept = $"""
            update public.authoring_generation
               set accepted_at = now(), accepted_by = '{world.Run.Admin:D}', accepted_refs = '[]'::jsonb
             where id = '{id:D}'
            """;
        (await RefusalOfAsync(owner, world, accept)).ConstraintName
            .ShouldBe("authoring_generation_result_not_accepted_check");
        (await RefusalOfAsync(app, world, update)).SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
    }

    [Theory]
    [InlineData("release_summary", "citations")]
    [InlineData("release_summary", "extra")]
    [InlineData("release_summary", "verdict")]
    [InlineData("release_summary", "two")]
    [InlineData("failure_triage", "citations")]
    [InlineData("failure_triage", "extra")]
    [InlineData("failure_triage", "verdict")]
    [InlineData("failure_triage", "two")]
    public async Task Answer_ClosedShapeViolation_FailsTheRunWithoutAText(string action, string broken)
    {
        await using var world = await SeedResultWorldAsync();
        var good = GoodAnswer(action);
        var bad = broken switch
        {
            "citations" => action == "release_summary"
                ? """{"statements":[{"text":"No citation.","citations":[]}]}"""
                : """{"statements":[{"text":"No citation.","citations":[],"hypothesis":"unknown","next_check":"Open the log."}]}""",
            "extra" => action == "release_summary"
                ? """{"statements":[{"text":"Extra member.","citations":[1],"confidence":"high"}]}"""
                : """{"statements":[{"text":"Extra member.","citations":[1],"confidence":"high","hypothesis":"unknown","next_check":"Open the log."}]}""",
            "verdict" => action == "release_summary"
                ? """{"statements":[{"text":"Root extra.","citations":[1]}],"verdict":"healthy"}"""
                : """{"statements":[{"text":"Root extra.","citations":[1],"hypothesis":"unknown","next_check":"Open the log."}],"verdict":"healthy"}""",
            _ => action == "release_summary"
                ? """{"statements":[{"text":"7777 failed.","citations":[64]}]}"""
                : """{"statements":[{"text":"7777 failed.","citations":[64],"hypothesis":"unknown","next_check":"Open line 8888."}]}""",
        };
        world.Spy.Content = bad;
        world.Spy.FindResult = new AuthoringLlmCallRecord(false, true, 0);

        var id = await GenerateAsync(world, action);

        (await world.Run.ScalarAsync<string>(
            $"select state || ':' || coalesce(error ->> 'code', '') from public.authoring_generation where id = '{id:D}'"))
            .ShouldBe("failed:llm_schema_violation");
        (await TextCountAsync(world)).ShouldBe(0);
        HasNoText((await GetAsync(world, id)).Body).ShouldBeTrue();
        var call = world.Calls.ShouldHaveSingleItem();
        call.Accepts!(bad).ShouldBeFalse();
        call.Accepts!(good).ShouldBeTrue();
    }

    [Theory]
    [InlineData("release_summary")]
    [InlineData("failure_triage")]
    public async Task Start_ReplaySameKey_ReusesTheRow_AndADifferentRequestConflicts(string action)
    {
        await using var world = await SeedResultWorldAsync();
        world.Spy.Content = GoodAnswer(action);
        var body = action == "release_summary" ? SummaryBody(world.Release) : TriageBody(world.Web.RunId);
        var key = NewKey();

        var first = await PostWithKeyAsync(world, body, key);
        first.Status.ShouldBe(HttpStatusCode.Accepted, first.Body.GetRawText());
        var id = first.Id("generation_id");

        var queued = await PostWithKeyAsync(world, body, key);
        queued.Status.ShouldBe(HttpStatusCode.Accepted, queued.Body.GetRawText());
        queued.Id("generation_id").ShouldBe(id);
        (await GenerationCountAsync(world)).ShouldBe(1);
        (await world.Run.ScalarAsync<long>(
            $"select count(*) from public.outbox where org_id = '{world.Run.Org:D}'")).ShouldBe(1);
        world.Spy.InvokeCalls.ShouldBe(0);

        await RunJobAsync(world, id);
        var done = await PostWithKeyAsync(world, body, key);
        done.Status.ShouldBe(HttpStatusCode.Accepted, done.Body.GetRawText());
        done.Id("generation_id").ShouldBe(id);
        done.Text("state").ShouldBe("succeeded");
        world.Spy.InvokeCalls.ShouldBe(1);
        (await world.Run.ScalarAsync<long>(
            $"select count(*) from public.healing_llm_call where org_id = '{world.Run.Org:D}'")).ShouldBe(1);
        (await TextCountAsync(world)).ShouldBe(1);

        var different = action == "release_summary"
            ? SummaryBody(world.Release, "en")
            : TriageBody(world.Web.RunId, revision: 1);
        JsonSerializer.Serialize(different).ShouldNotBe(JsonSerializer.Serialize(body));
        var conflict = await PostWithKeyAsync(world, different, key);
        conflict.Status.ShouldBe(HttpStatusCode.Conflict, conflict.Body.GetRawText());
        conflict.ErrorCode.ShouldBe("idempotency_conflict");
        (await GenerationCountAsync(world)).ShouldBe(1);
        world.Spy.InvokeCalls.ShouldBe(1);
    }

    private static Task<ApiAnswer> PostWithKeyAsync(ResultWorld world, object body, string key) =>
        world.Run.Client.SendAsync(HttpMethod.Post, world.Url, world.Run.As(world.Run.Admin), body, key);

    private static string ErrorJson(ApiAnswer answer) =>
        answer.Body.GetProperty("error").GetRawText();

    private static string DetailPath(ApiAnswer answer) =>
        answer.Body.GetProperty("error").GetProperty("details")[0].GetProperty("path").GetString()!;

    private static async Task<string?> RefusalAsRoleAsync(string connectionString, string role, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Token);
        await using (var setRole = new NpgsqlCommand($"set role {role}", connection))
        {
            await setRole.ExecuteNonQueryAsync(Token);
        }

        await using var command = new NpgsqlCommand(sql, connection);
        try
        {
            await command.ExecuteNonQueryAsync(Token);
            return null;
        }
        catch (PostgresException error)
        {
            return error.SqlState;
        }
    }

    private static async Task<Guid> SeedForeignFailedRunAsync(ResultWorld world)
    {
        var run = world.Run;
        var id = Guid.CreateVersion7();
        var tag = Guid.NewGuid().ToString("N");
        var (suite, suiteRevision, manifest, caseId, revisionId, executionKey) =
            (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(),
             Guid.CreateVersion7(), Guid.CreateVersion7(),
             Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{tag}|exec|1"))));
        await run.ExecuteAsync($$"""
            insert into public.suite (id, org_id, project_id, name, slug)
            values ('{{suite:D}}', '{{run.ForeignOrg:D}}', '{{run.ForeignProject:D}}', 'Foreign {{tag}}', 'foreign-{{tag}}');
            insert into public.suite_revision (id, org_id, suite_id, revision_no, revision_hash, shard_strategy, retry_policy)
            values ('{{suiteRevision:D}}', '{{run.ForeignOrg:D}}', '{{suite:D}}', 1, 'sha256:{{tag}}{{tag}}',
                    '{"kind":"none"}', '{"max_retries":0}');
            insert into public.manifest (id, org_id, project_id, manifest_hash, schema_version, suite_revision_id,
                                         environment_revision_id, shard_plan, matrix, env_needs, planned_count, document, verified_by)
            values ('{{manifest:D}}', '{{run.ForeignOrg:D}}', '{{run.ForeignProject:D}}', 'sha256:{{tag}}{{tag}}', 1,
                    '{{suiteRevision:D}}', '{{run.ForeignEnvironmentRevision:D}}', '{}', '{}', '{}', 1, '{}', 'seed');
            insert into public.run (id, org_id, project_id, manifest_id, suite_revision_id, environment_revision_id,
                                    ci_run_ref, test_commit, collection_deadline_at, late_window_minutes)
            values ('{{id:D}}', '{{run.ForeignOrg:D}}', '{{run.ForeignProject:D}}', '{{manifest:D}}',
                    '{{suiteRevision:D}}', '{{run.ForeignEnvironmentRevision:D}}', null, null,
                    now() + interval '2 hours', 1440);
            insert into public.test_case (id, org_id, project_id, annotation_id, name, framework, first_seen_commit)
            values ('{{caseId:D}}', '{{run.ForeignOrg:D}}', '{{run.ForeignProject:D}}', gen_random_uuid(),
                    'foreign-00001', 'playwright', 'abcdef0');
            insert into public.test_revision (id, org_id, case_id, revision_hash, commit_sha, file_path, framework,
                                              content_sha256, assertion_hash)
            values ('{{revisionId:D}}', '{{run.ForeignOrg:D}}', '{{caseId:D}}', 'sha256:' || repeat('a', 64),
                    'abcdef0', 'tests/1.spec.ts', 'playwright', 'sha256:' || repeat('a', 64),
                    'sha256:' || repeat('a', 64));
            insert into public.planned_execution (id, org_id, run_id, execution_key, case_revision_id, variant_hash,
                                                  target_env, shard_id)
            values (gen_random_uuid(), '{{run.ForeignOrg:D}}', '{{id:D}}', '{{executionKey}}', '{{revisionId:D}}',
                    'sha256:' || repeat('a', 64), 'staging', 'shard-1');
            insert into public.case_attempt (id, org_id, run_id, execution_key, case_id, attempt_no, raw_status,
                                             normalized_status, created_at)
            values (gen_random_uuid(), '{{run.ForeignOrg:D}}', '{{id:D}}', '{{executionKey}}', '{{caseId:D}}', 1,
                    'failed', 'failed', now() - interval '1 hour');
            insert into public.evidence_revision (id, org_id, run_id, revision_no, completeness, missing, outcome,
                                                  event_watermark, manifest_hash, created_at)
            values (gen_random_uuid(), '{{run.ForeignOrg:D}}', '{{id:D}}', 1, 'complete', '{}', 'all_passed', 0,
                    'sha256:{{tag}}{{tag}}', now());
            """);
        return id;
    }
}
