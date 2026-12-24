using System.Net;
using System.Text.Json;
using Evidgate.Modules.Healing.Application;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

// Fingerprint boundaries on real PostgreSQL and over HTTP, beside the stored-value tests in .Fingerprint.cs.
public sealed partial class IncidentRecordingTests
{
    [Fact]
    public async Task App_Role_Cannot_Insert_An_Incident_With_A_Fingerprint_Version()
    {
        await using var world = await StartAsync(1);
        var run = await SiblingRunAsync(world);
        var attempt = await AttemptAsync(run, 0, 1, "failed");
        var connection = fixture.AppConnectionString(world.Database);
        var keys = new (string Name, object Value)[] { ("org_id", world.Org), ("project_id", world.Project), ("attempt", attempt) };

        await using (var positive = await TenantScope.BeginAsync(connection, world.Org))
        {
            (await positive.ExecuteAsync(InsertIncidentSql(versioned: false), keys))
                .ShouldBe(1, "an incident without a fingerprint is accepted");
        }

        await using var refused = await TenantScope.BeginAsync(connection, world.Org);
        var error = await refused.CaptureErrorAsync(InsertIncidentSql(versioned: true), keys);
        error.SqlState.ShouldBe("23514");
        error.MessageText.ShouldContain("incident fingerprint cannot be inserted");
    }

    [Fact]
    public async Task Backfill_Fills_More_Than_A_Batch_For_One_Org_And_The_Second_Org()
    {
        await using var owned = await fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartDedicatedAsync(owned.Name);
        await using var other = await StartDedicatedAsync(owned.Name);
        var mine = await SeedCapturedIncidentsAsync(world, IncidentFingerprintBackfill.BatchSize + 1);
        var theirs = await SeedCapturedIncidentsAsync(other, 3);
        mine.Length.ShouldBe(IncidentFingerprintBackfill.BatchSize + 1);
        theirs.Length.ShouldBe(3);

        var order = new List<Guid>();
        await RunBackfillAsync(world, new IncidentFingerprintRegistry(
            "fp1",
            new Dictionary<string, Func<IncidentFingerprintInput, string?>>(StringComparer.Ordinal)
            {
                ["fp1"] = input =>
                {
                    order.Add(input.CaseId);
                    return IncidentFingerprintV1.Compute(input);
                },
            }));

        // The second organisation is served between the batches of the first, never after its whole backlog.
        order.Count.ShouldBe(mine.Length + theirs.Length);
        order[^1].ShouldBe(world.Plan.Executions[0].CaseId);

        foreach (var id in mine)
        {
            var value = Print(await StoredAsync(world, id));
            value.ShouldStartWith("sha256:");
            value.ShouldEndWith("|fp1");
        }

        foreach (var id in theirs)
        {
            var value = Print(await StoredAsync(other, id));
            value.ShouldStartWith("sha256:");
            value.ShouldEndWith("|fp1");
        }
    }

    [Fact]
    public async Task Uncaptured_Incident_Answers_Null_Fingerprint_On_List_And_Detail()
    {
        await using var world = await StartAsync(1);
        var incident = await PendingIncidentAsync(world);
        await using var api = hosts.GrantAll(world.Database);
        using var client = api.CreateClient();
        var user = Guid.CreateVersion7();

        var list = await client.SendAsync(
            HttpMethod.Get, $"/v1/projects/{world.Project}/incidents", TenancyApiFactory.Caller(world.Org, user));
        list.Status.ShouldBe(HttpStatusCode.OK);
        var item = list.Body.GetProperty("items").EnumerateArray()
            .Single(row => row.GetProperty("id").GetGuid() == incident);
        AssertNullMember(item, "fingerprint");
        AssertNullMember(item, "fingerprint_version");

        var detail = await client.SendAsync(
            HttpMethod.Get, $"/v1/incidents/{incident}", TenancyApiFactory.Caller(world.Org, user));
        detail.Status.ShouldBe(HttpStatusCode.OK);
        AssertNullMember(detail.Body, "fingerprint");
        AssertNullMember(detail.Body, "fingerprint_version");
    }

    private static string InsertIncidentSql(bool versioned) => $"""
        insert into public.incident
          (id, org_id, project_id, run_id, attempt_id, case_id, case_revision_id, execution_key, engine{(versioned ? ", fingerprint_version" : "")})
        select gen_random_uuid(), a.org_id, @project_id, a.run_id, a.id, a.case_id, p.case_revision_id,
               a.execution_key, 'playwright'{(versioned ? ", 'fp1'" : "")}
          from public.case_attempt a
          join public.planned_execution p
            on p.org_id = a.org_id and p.run_id = a.run_id and p.execution_key = a.execution_key
         where a.org_id = @org_id and a.id = @attempt
        """;

    private static void AssertNullMember(JsonElement body, string name)
    {
        body.TryGetProperty(name, out var member).ShouldBeTrue($"{name} is present");
        member.ValueKind.ShouldBe(JsonValueKind.Null, name);
    }

    private async Task<Guid[]> SeedCapturedIncidentsAsync(World world, int count)
    {
        await InsertPendingIncidentsAsync(world, count);
        (await MarkIncidentsCapturedAsync(world)).ShouldBe(count);
        return [.. await fixture.ColumnAsync<Guid>(
            world.Database,
            $"select id from public.incident where org_id = '{world.Org:D}' and content_hash is not null order by id")];
    }

    private async Task InsertPendingIncidentsAsync(World world, int count)
    {
        var execution = world.Plan.Executions[0];
        await using var owner = await OwnerScopeAsync(world);
        (await owner.ExecuteAsync(
            """
            with own as (
                select org_id, project_id, manifest_id, suite_revision_id, environment_revision_id
                  from public.run
                 where org_id = @org_id and id = @own_run_id
            ), sibling as (
                insert into public.run
                  (id, org_id, project_id, manifest_id, suite_revision_id, environment_revision_id,
                   collection_deadline_at, late_window_minutes)
                select gen_random_uuid(), o.org_id, o.project_id, o.manifest_id, o.suite_revision_id,
                       o.environment_revision_id, now() + interval '2 hours', 1440
                  from own o
                returning id
            ), planned as (
                insert into public.planned_execution
                  (id, org_id, run_id, execution_key, case_revision_id, variant_hash, target_env, shard_id)
                select gen_random_uuid(), @org_id, s.id,
                       md5(s.id::text || ':' || g::text) || md5(g::text || ':' || s.id::text),
                       @case_revision_id, @variant_hash, 'staging', 'shard-1'
                  from sibling s cross join generate_series(1, @count) g
                returning run_id, execution_key
            ), attempts as (
                insert into public.case_attempt
                  (id, org_id, run_id, execution_key, case_id, attempt_no, raw_status, normalized_status, started_at)
                select gen_random_uuid(), @org_id, p.run_id, p.execution_key, @case_id, 1, 'failed', 'failed', now()
                  from planned p
                returning id, run_id, execution_key, case_id
            )
            insert into public.incident
              (id, org_id, project_id, run_id, attempt_id, case_id, case_revision_id, execution_key, engine)
            select uuidv7(), @org_id, @project_id, a.run_id, a.id, a.case_id, @case_revision_id, a.execution_key,
                   'playwright'
              from attempts a
            """,
            ("org_id", world.Org), ("own_run_id", world.Plan.RunId), ("count", count),
            ("case_id", execution.CaseId), ("case_revision_id", execution.CaseRevisionId),
            ("variant_hash", PlanVariantHash), ("project_id", world.Project))).ShouldBe(count);
        await owner.CommitAsync();
    }

    private async Task<int> MarkIncidentsCapturedAsync(World world)
    {
        await using var owner = await OwnerScopeAsync(world);
        var updated = await owner.ExecuteAsync(
            """
            update public.incident i
               set context_state = 'partial', error_class = 'timeout',
                   error_text = 'TimeoutError: locator.click: Timeout 5000ms exceeded.',
                   error_text_truncated = false, locator_strategy = 'css',
                   old_locator = '#row-42 > button', locator_action = 'click',
                   content_hash = 'sha256:' || repeat('b', 64),
                   redaction_report_hash = 'sha256:' || repeat('a', 64),
                   context_missing = '[]'::jsonb, suite_revision_id = r.suite_revision_id,
                   environment_revision_id = r.environment_revision_id
              from public.run r
             where r.org_id = i.org_id and r.id = i.run_id and i.org_id = @org_id
            """,
            ("org_id", world.Org));
        await owner.CommitAsync();
        return updated;
    }
}
