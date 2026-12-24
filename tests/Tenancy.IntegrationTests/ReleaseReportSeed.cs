using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Shouldly;

namespace Tenancy.IntegrationTests;

/// <summary>A project of the manual run world and the environment revision its runs and release components point at.</summary>
/// <param name="Project">The project.</param>
/// <param name="EnvironmentRevision">An environment revision of that project.</param>
internal readonly record struct ReportTenant(Guid Project, Guid EnvironmentRevision)
{
    /// <summary>The world's own project.</summary>
    internal static ReportTenant Of(ManualRunWorld world) => new(world.Project, world.EnvironmentRevision);

    /// <summary>The sibling project of the same organization.</summary>
    internal static ReportTenant SiblingOf(ManualRunWorld world) => new(world.SiblingProject, world.SiblingEnvironmentRevision);
}

/// <summary>One seeded counted run: its plan has <paramref name="Cases"/> executions, one per case, named by index.</summary>
/// <param name="RunId">The run.</param>
/// <param name="Tag">The tag the case, revision and execution ids derive from.</param>
/// <param name="Prefix">The case name prefix.</param>
/// <param name="Cases">How many cases the plan holds.</param>
internal sealed record SeededRun(Guid RunId, string Tag, string Prefix, int Cases)
{
    /// <summary>The evidence revision the seed froze.</summary>
    internal int Revision { get; init; } = 1;

    /// <summary>The catalogue case at the one-based <paramref name="index"/>.</summary>
    internal Guid CaseId(int index) => ReleaseReportSeed.Derived(Tag, "case", index);

    /// <summary>The name of the case at the one-based <paramref name="index"/>.</summary>
    internal string Name(int index) => ReleaseReportSeed.NameOf(Prefix, index);
}

/// <summary>One component's stored evaluation inside a release decision.</summary>
/// <param name="ComponentId">The component key.</param>
/// <param name="RunId">The counted run, or null.</param>
/// <param name="EvidenceRevision">The revision of that run the decision read, or null.</param>
/// <param name="Status"><c>evaluated</c> or <c>missing</c>.</param>
/// <param name="Decision">The component's decision, or null.</param>
/// <param name="Reasons">The component's reason codes.</param>
internal sealed record StoredComponent(
    string ComponentId,
    Guid? RunId,
    int? EvidenceRevision,
    string Status,
    string? Decision,
    string[] Reasons)
{
    /// <summary>An evaluated component judged from <paramref name="run"/>.</summary>
    internal static StoredComponent Judged(string key, SeededRun run, string decision, params string[] reasons) =>
        new(key, run.RunId, run.Revision, "evaluated", decision, reasons);

    /// <summary>A component the decision found no run for.</summary>
    internal static StoredComponent Missing(string key) =>
        new(key, null, null, "missing", null, ["component_run_unbound"]);
}

/// <summary>
/// Owner-written parents of a release report: releases and their components, counted runs with their plan, attempts and
/// evidence revisions, and stored release decisions. All of it is set-based SQL, so a plan of thousands of executions
/// costs a handful of statements.
/// </summary>
internal static class ReleaseReportSeed
{
    private const string Hash = "'sha256:' || repeat('a', 64)";

    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    /// <summary>The id of one derived row; the SQL builds the same text, so a test can name a row it seeded by index.</summary>
    internal static Guid Derived(string tag, string kind, int index) =>
        Guid.ParseExact(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Key(tag, kind, index))))[..32], "N");

    /// <summary>The display name of the case at <paramref name="index"/>.</summary>
    internal static string NameOf(string prefix, int index) =>
        string.Create(CultureInfo.InvariantCulture, $"{prefix}-{index:D5}");

    /// <summary>
    /// A release of the project with the given component keys, active unless <paramref name="active"/> is false. Only the
    /// first component carries a label, so a test sees both a labelled and an unlabelled one.
    /// </summary>
    internal static async Task<Guid> SeedReleaseAsync(
        ManualRunWorld world,
        ReportTenant tenant,
        string name,
        IReadOnlyList<string> components,
        bool active = true)
    {
        var release = Guid.CreateVersion7();
        var rows = components.Select((key, index) => string.Create(
            CultureInfo.InvariantCulture,
            $"('{Guid.CreateVersion7():D}', '{world.Org:D}', '{release:D}', '{key}', 'sha256:{new string("0123456789abcdef"[index % 16], 64)}', '{tenant.EnvironmentRevision:D}', {(index == 0 ? "'Release candidate'" : "null")})"));
        await world.ExecuteAsync($"""
            insert into public.release (id, org_id, project_id, name, created_by)
            values ('{release:D}', '{world.Org:D}', '{tenant.Project:D}', '{name}', 'seed');
            insert into public.release_component (id, org_id, release_id, component_key, digest, environment_revision_id, label)
            values {string.Join(",\n       ", rows)};
            {(active ? $"update public.release set state = 'active' where id = '{release:D}';" : string.Empty)}
            """);

        return release;
    }

    /// <summary>
    /// A run of the project with <paramref name="cases"/> planned executions, one per case. <paramref name="statuses"/>
    /// gives the attempt of the case at each position (one-based): a normalized status, <c>flaky</c> (a failed attempt
    /// then a passed one) or <c>none</c> (planned, never attempted); positions past the list pass. The attempts come
    /// before the evidence revision, which freezes them. A CI run carries the CI reference and the commit a hosted run
    /// lacks, so two seeds with the same plan differ in everything a run records about where it came from.
    /// </summary>
    internal static async Task<SeededRun> SeedRunAsync(
        ManualRunWorld world,
        ReportTenant tenant,
        string prefix,
        int cases,
        IReadOnlyList<string>? statuses = null,
        bool ci = true)
    {
        var tag = Guid.NewGuid().ToString("N");
        var run = Guid.CreateVersion7();
        var (suite, suiteRevision, manifest) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var list = string.Join(", ", (statuses ?? []).Select(status => $"'{status}'"));
        var count = cases.ToString(CultureInfo.InvariantCulture);
        var (caseId, revisionId, key) = (IdSql(tag, "case"), IdSql(tag, "rev"), KeySql(tag));
        var origin = ci
            ? """'{"provider":"github","repository_id":"1","run_id":"2","run_attempt":"1"}'::jsonb, 'abcdef0'"""
            : "null, null";
        await world.ExecuteAsync($$"""
            insert into public.suite (id, org_id, project_id, name, slug)
            values ('{{suite:D}}', '{{world.Org:D}}', '{{tenant.Project:D}}', 'Suite {{tag}}', 'suite-{{tag}}');
            insert into public.suite_revision (id, org_id, suite_id, revision_no, revision_hash, shard_strategy, retry_policy)
            values ('{{suiteRevision:D}}', '{{world.Org:D}}', '{{suite:D}}', 1, 'sha256:{{tag}}{{tag}}', '{"kind":"none"}', '{"max_retries":0}');
            insert into public.manifest (id, org_id, project_id, manifest_hash, schema_version, suite_revision_id, environment_revision_id,
                                         shard_plan, matrix, env_needs, planned_count, document, verified_by)
            values ('{{manifest:D}}', '{{world.Org:D}}', '{{tenant.Project:D}}', 'sha256:{{tag}}{{tag}}', 1, '{{suiteRevision:D}}',
                    '{{tenant.EnvironmentRevision:D}}', '{}', '{}', '{}', {{count}}, '{}', 'seed');
            insert into public.run (id, org_id, project_id, manifest_id, suite_revision_id, environment_revision_id,
                                    ci_run_ref, test_commit, collection_deadline_at, late_window_minutes)
            values ('{{run:D}}', '{{world.Org:D}}', '{{tenant.Project:D}}', '{{manifest:D}}', '{{suiteRevision:D}}',
                    '{{tenant.EnvironmentRevision:D}}', {{origin}}, now() + interval '2 hours', 1440);
            insert into public.test_case (id, org_id, project_id, annotation_id, name, framework, first_seen_commit)
            select {{caseId}}, '{{world.Org:D}}', '{{tenant.Project:D}}', gen_random_uuid(), '{{prefix}}-' || lpad(g::text, 5, '0'), 'playwright', 'abcdef0'
              from generate_series(1, {{count}}) g;
            insert into public.test_revision (id, org_id, case_id, revision_hash, commit_sha, file_path, framework, content_sha256, assertion_hash)
            select {{revisionId}}, '{{world.Org:D}}', {{caseId}}, {{Hash}}, 'abcdef0', 'tests/' || g || '.spec.ts', 'playwright', {{Hash}}, {{Hash}}
              from generate_series(1, {{count}}) g;
            insert into public.planned_execution (id, org_id, run_id, execution_key, case_revision_id, variant_hash, target_env, shard_id)
            select gen_random_uuid(), '{{world.Org:D}}', '{{run:D}}', {{key}}, {{revisionId}}, {{Hash}}, 'staging', 'shard-1'
              from generate_series(1, {{count}}) g;
            insert into public.case_attempt (id, org_id, run_id, execution_key, case_id, attempt_no, raw_status, normalized_status, created_at)
            select gen_random_uuid(), '{{world.Org:D}}', '{{run:D}}', {{key}}, {{caseId}}, a.no, a.status, a.status, now() - interval '1 hour'
              from (select g, coalesce((array[{{list}}]::text[])[g], 'passed') as status from generate_series(1, {{count}}) g) s
             cross join lateral (
                   select 1 as no, case when s.status = 'flaky' then 'failed' else s.status end as status where s.status <> 'none'
                   union all
                   select 2, 'passed' where s.status = 'flaky') a;
            """);
        await AddRevisionAsync(world, run);

        return new SeededRun(run, tag, prefix, cases);
    }

    /// <summary>One more attempt of the case at <paramref name="index"/>, created after every revision already frozen.</summary>
    internal static Task AddAttemptAsync(ManualRunWorld world, SeededRun run, int index, int attemptNo, string status) =>
        world.ExecuteAsync($"""
            insert into public.case_attempt (id, org_id, run_id, execution_key, case_id, attempt_no, raw_status, normalized_status, created_at)
            select gen_random_uuid(), '{world.Org:D}', '{run.RunId:D}', {KeySql(run.Tag, index)}, '{run.CaseId(index):D}', {attemptNo}, '{status}', '{status}',
                   now() + interval '1 second';
            """);

    /// <summary>
    /// Freezes the attempts written so far into the run's next evidence revision and returns its number. <paramref name="ahead"/>
    /// places its freeze stamp after attempts added later; the seed itself freezes at now.
    /// </summary>
    internal static async Task<int> AddRevisionAsync(ManualRunWorld world, Guid run, TimeSpan? ahead = null)
    {
        var seconds = (ahead ?? TimeSpan.Zero).TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);
        await world.ExecuteAsync($$"""
            insert into public.evidence_revision (id, org_id, run_id, revision_no, completeness, missing, outcome, event_watermark, manifest_hash, created_at)
            select gen_random_uuid(), '{{world.Org:D}}', '{{run:D}}', coalesce(max(e.revision_no), 0) + 1, 'complete', '{}', 'all_passed', 0,
                   (select m.manifest_hash from public.manifest m join public.run r on r.org_id = m.org_id and r.manifest_id = m.id
                     where r.org_id = '{{world.Org:D}}' and r.id = '{{run:D}}'),
                   now() + interval '{{seconds}} seconds'
              from public.evidence_revision e where e.org_id = '{{world.Org:D}}' and e.run_id = '{{run:D}}';
            """);

        return await world.ScalarAsync<int>(
            $"select max(revision_no) from public.evidence_revision where org_id = '{world.Org:D}' and run_id = '{run:D}'");
    }

    /// <summary>A policy revision of the project; the number after the newest one.</summary>
    internal static async Task<Guid> SeedPolicyAsync(ManualRunWorld world, Guid project)
    {
        var policy = Guid.CreateVersion7();
        await world.ExecuteAsync($$"""
            insert into public.policy_revision (id, org_id, project_id, revision_no, hash, body, created_by)
            select '{{policy:D}}', '{{world.Org:D}}', '{{project:D}}', coalesce(max(revision_no), 0) + 1,
                   'sha256:' || encode(sha256(convert_to('{{policy:D}}', 'UTF8')), 'hex'), '{}', '{{Guid.CreateVersion7():D}}'
              from public.policy_revision where org_id = '{{world.Org:D}}' and project_id = '{{project:D}}';
            """);

        return policy;
    }

    /// <summary>
    /// A stored decision of the release under <paramref name="policy"/>. The newest decision is the one with the latest
    /// <paramref name="createdAt"/>, so a test orders decisions by passing times, never by insertion order. With
    /// <paramref name="manual"/> the decision also carries an (empty) manual evidence pin, as one taken with manual runs does.
    /// </summary>
    internal static async Task<Guid> SeedDecisionAsync(
        ManualRunWorld world,
        Guid release,
        Guid policy,
        string decision,
        IReadOnlyList<string> reasons,
        IReadOnlyList<StoredComponent> components,
        DateTimeOffset createdAt,
        bool manual = false)
    {
        var id = Guid.CreateVersion7();
        var evaluations = JsonSerializer.Serialize(components, Wire).Replace("'", "''", StringComparison.Ordinal);
        var completeness = decision == "PASS" ? "complete" : "incomplete";
        var pin = manual ? """'{"revisions":[]}'::jsonb, 'sha256:' || repeat('c', 64)""" : "null, null";
        await world.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $$"""
            insert into public.release_decision
                (id, org_id, release_id, policy_revision_id, component_evaluations, completeness, decision, reasons, inputs_hash,
                 manual_inputs, manual_inputs_hash, created_at)
            values ('{{id:D}}', '{{world.Org:D}}', '{{release:D}}', '{{policy:D}}', '{{evaluations}}'::jsonb, '{{completeness}}', '{{decision}}',
                    array[{{string.Join(", ", reasons.Select(reason => $"'{reason}'"))}}]::text[],
                    'sha256:' || encode(sha256(convert_to('{{id:D}}', 'UTF8')), 'hex'), {{pin}}, '{{createdAt:O}}'::timestamptz);
            """));

        return id;
    }

    /// <summary>A manual case linked to an automated case, by the row a real link writes.</summary>
    internal static Task LinkAsync(ManualRunWorld world, Guid project, Guid manualCase, Guid automatedCase) =>
        world.ExecuteAsync($"""
            insert into public.manual_case_link (id, org_id, project_id, manual_test_case_id, test_case_id)
            values ('{Guid.CreateVersion7():D}', '{world.Org:D}', '{project:D}', '{manualCase:D}', '{automatedCase:D}');
            """);

    /// <summary>A requirement of the project at version one, linked to one manual case.</summary>
    internal static async Task<Guid> SeedRequirementAsync(ManualRunWorld world, Guid project, string title, Guid manualCase)
    {
        var requirement = Guid.CreateVersion7();
        var version = Guid.CreateVersion7();
        await world.ExecuteAsync($"""
            insert into public.requirement (id, org_id, project_id, kind, title, head_version_no)
            values ('{requirement:D}', '{world.Org:D}', '{project:D}', 'user_story', '{title}', 1);
            insert into public.requirement_version (id, org_id, project_id, requirement_id, version_no, body, content_hash, source)
            values ('{version:D}', '{world.Org:D}', '{project:D}', '{requirement:D}', 1, 'Requirement body', {Hash}, 'manual');
            insert into public.requirement_link (id, org_id, project_id, requirement_id, requirement_version_id, manual_test_case_id)
            values ('{Guid.CreateVersion7():D}', '{world.Org:D}', '{project:D}', '{requirement:D}', '{version:D}', '{manualCase:D}');
            """);

        return requirement;
    }

    /// <summary>
    /// The outcome of every planned execution of the run, counted directly from <c>planned_execution</c> and
    /// <c>case_attempt</c>: no attempt is <c>no_result</c>, a passed latest attempt after a failure is <c>flaky</c>, and
    /// otherwise the latest attempt's status.
    /// </summary>
    internal static async Task<Dictionary<string, long>> DirectCountsAsync(ManualRunWorld world, Guid run)
    {
        var rows = await world.ScalarAsync<string>($$"""
            select coalesce(jsonb_object_agg(outcome, n), '{}'::jsonb)::text
              from (select case when latest.normalized_status is null then 'no_result'
                                when latest.normalized_status = 'passed' and latest.had_failure then 'flaky'
                                else latest.normalized_status end as outcome,
                           count(*) as n
                      from public.planned_execution p
                      left join lateral (
                            select a.normalized_status,
                                   bool_or(a.normalized_status in ('failed', 'timed_out', 'error')) over () as had_failure
                              from public.case_attempt a
                             where a.org_id = p.org_id and a.run_id = p.run_id and a.execution_key = p.execution_key
                             order by a.attempt_no desc limit 1) latest on true
                     where p.org_id = '{{world.Org:D}}' and p.run_id = '{{run:D}}'
                     group by 1) s
            """);

        return JsonSerializer.Deserialize<Dictionary<string, long>>(rows).ShouldNotBeNull();
    }

    private static string Key(string tag, string kind, int index) =>
        string.Create(CultureInfo.InvariantCulture, $"{tag}|{kind}|{index}");

    // The SQL twin of Derived: the same text, hashed, as a uuid, for the series variable g.
    private static string IdSql(string tag, string kind) =>
        $"substr(encode(sha256(convert_to('{tag}|{kind}|' || g::text, 'UTF8')), 'hex'), 1, 32)::uuid";

    // The execution key of the plan row at the series variable g, or at a fixed position.
    private static string KeySql(string tag) =>
        $"encode(sha256(convert_to('{tag}|exec|' || g::text, 'UTF8')), 'hex')";

    private static string KeySql(string tag, int index) =>
        string.Create(CultureInfo.InvariantCulture, $"encode(sha256(convert_to('{tag}|exec|{index}', 'UTF8')), 'hex')");
}
