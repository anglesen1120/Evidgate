// Rows and reads the evidence-freshness suites share. Revisions, evaluations and run states are written as the
// superuser, so a case states the exact instants and verdicts the reads must report.
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Shouldly;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>The members of one <c>components[]</c> entry that are read when the decision is served.</summary>
internal sealed record ServedEvidence(
    string? State,
    string? Completeness,
    string? Outcome,
    string? PolicyHash,
    DateTimeOffset? EvidenceAt,
    DateTimeOffset? LateUntil);

/// <summary>One <c>evaluation</c> row of a run's revision; the hash tells the rows of one run apart.</summary>
internal sealed record SeededEvaluation(
    int Revision,
    char HashFill = 'a',
    string Completeness = "complete",
    string Outcome = "all_passed",
    string Decision = "PASS",
    string Mode = "live");

internal static class FreshnessSeed
{
    internal static string Hash(char fill) => "sha256:" + new string(fill, 64);

    internal static string Instant(DateTimeOffset at) => $"'{at.ToString("O", CultureInfo.InvariantCulture)}'::timestamptz";

    /// <summary>The one instant a query returns.</summary>
    internal static async Task<DateTimeOffset> InstantAsync(PostgresTenancyFixture fixture, string database, string sql) =>
        new(await fixture.ScalarAsync<DateTime>(database, sql));

    /// <summary>When the release recorded the component and its build digest.</summary>
    internal static Task<DateTimeOffset> DigestRecordedAtAsync(
        PostgresTenancyFixture fixture,
        RunCreationTests.World world,
        Guid release,
        string key) =>
        InstantAsync(
            fixture,
            world.Database,
            $"select created_at from public.release_component where release_id = '{release}' and component_key = '{key}'");

    /// <summary>One frozen revision of the run, at <paramref name="at"/> or now.</summary>
    internal static Task FreezeAsync(
        PostgresTenancyFixture fixture,
        string database,
        Guid org,
        Guid run,
        int revision,
        DateTimeOffset? at = null) =>
        fixture.ExecuteAsync(
            database,
            $"""
            insert into public.evidence_revision
              (id, org_id, run_id, revision_no, completeness, outcome, event_watermark, manifest_hash, created_at)
            values ('{Guid.CreateVersion7()}', '{org}', '{run}', {revision}, 'complete', 'all_passed', 0, '{Hash('e')}',
                    {(at is { } instant ? Instant(instant) : "now()")})
            """);

    internal static Task EvaluateAsync(
        PostgresTenancyFixture fixture,
        RunCreationTests.World world,
        Guid run,
        Guid policy,
        SeededEvaluation row) =>
        fixture.ExecuteAsync(
            world.Database,
            $$"""
            insert into public.evaluation
              (id, org_id, run_id, evidence_revision, policy_revision_id, policy_hash, manifest_hash, completeness,
               missing, outcome, decision, reasons, evaluator_version, mode, exceptions_hash, exceptions_as_of)
            values ('{{Guid.CreateVersion7()}}', '{{world.Org}}', '{{run}}', {{row.Revision}}, '{{policy}}',
                    '{{Hash(row.HashFill)}}', '{{Hash('e')}}', '{{row.Completeness}}', '{}', '{{row.Outcome}}',
                    '{{row.Decision}}', '{}', '1.0.0', '{{row.Mode}}', '{{Hash('f')}}', now())
            """);

    /// <summary>A run of the component's build, created and bound to the release through the served routes.</summary>
    internal static async Task<Guid> BoundRunAsync(RunCreationTests.World world, Guid release, string key, char fill)
    {
        var run = await ReleaseIntegrationTests.RunWithAsync(world, ReleaseIntegrationTests.Components((key, fill)));
        var bound = await ReleaseIntegrationTests.BindAsync(world, release, run);
        bound.Status.ShouldBe(HttpStatusCode.Created, bound.ErrorMessage);

        return run;
    }

    /// <summary>Moves a run to a state the state machine does not reach in one step, so triggers are off.</summary>
    internal static Task SetRunAsync(PostgresTenancyFixture fixture, string database, Guid run, string assignments) =>
        fixture.ExecuteAsync(
            database,
            $"set session_replication_role = replica; update public.run set {assignments} where id = '{run}';");

    internal static Task<ApiAnswer> ReadReleaseAsync(
        RunCreationTests.World world,
        Guid release,
        Action<HttpRequestHeaders>? caller = null) =>
        world.Client.SendAsync(HttpMethod.Get, $"/v1/releases/{release:D}/decision", caller ?? world.Admin);

    internal static Task<ApiAnswer> ReadRunAsync(
        RunCreationTests.World world,
        Guid run,
        Action<HttpRequestHeaders>? caller = null) =>
        world.Client.SendAsync(HttpMethod.Get, $"/v1/runs/{run:D}/decision", caller ?? world.Admin);

    internal static JsonElement Component(ApiAnswer answer, string key)
    {
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);

        return answer.Body.GetProperty("components").EnumerateArray()
            .Single(component => component.GetProperty("component_id").GetString() == key);
    }

    /// <summary>The read-time members of one component; an absent member throws rather than reading as null.</summary>
    internal static ServedEvidence Served(ApiAnswer answer, string key)
    {
        var component = Component(answer, key);

        return new ServedEvidence(
            component.GetProperty("evidence_state").GetString(),
            component.GetProperty("completeness").GetString(),
            component.GetProperty("outcome").GetString(),
            component.GetProperty("policy_hash").GetString(),
            Time(component.GetProperty("evidence_at")),
            Time(component.GetProperty("late_until")));
    }

    private static DateTimeOffset? Time(JsonElement member) =>
        member.ValueKind == JsonValueKind.Null ? null : member.GetDateTimeOffset();
}
