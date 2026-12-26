// `late_until`: the end of the window in which a finished run still accepts late results, served only while it is open.
using System.Net;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;
using Npgsql;
using NpgsqlTypes;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.FreshnessSeed;

namespace Tenancy.IntegrationTests;

[Trait("Category", "Docker")]
public sealed class ReleaseLateWindowTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public ReleaseLateWindowTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) => (_fixture, _hosts) = (fixture, hosts);

    /// <summary>
    /// One decision over runs in every state around the window's end. A complete run is measured from its completion, an
    /// incomplete one from its collection deadline; the other instant is set far off, so reading it would show.
    /// </summary>
    [Fact]
    public async Task LateUntil_IsTheEndOfAnOpenWindow_AndNullOtherwise()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var anchor = await InstantAsync(_fixture, world.Database, "select date_trunc('second', now())");
        var open = Instant(anchor.AddMinutes(-30));
        var passed = Instant(anchor.AddMinutes(-61));
        var far = Instant(anchor.AddDays(300));
        (string Key, char Fill, string Run, DateTimeOffset? LateUntil)[] cases =
        [
            ("complete-open", 'a', $"state = 'complete', completed_at = {open}, collection_deadline_at = {far}", anchor.AddMinutes(30)),
            ("complete-passed", 'b', $"state = 'complete', completed_at = {passed}, collection_deadline_at = {far}", null),
            ("complete-unstamped", 'c', $"state = 'complete', completed_at = null, collection_deadline_at = {open}", null),
            ("incomplete-open", 'd', $"state = 'incomplete', collection_deadline_at = {open}", anchor.AddMinutes(30)),
            ("incomplete-passed", 'e', $"state = 'incomplete', collection_deadline_at = {passed}", null),
            ("canceled-open", 'f', $"state = 'canceled', collection_deadline_at = {open}", null),
            ("canceled-passed", '2', $"state = 'canceled', collection_deadline_at = {passed}", null),
            ("running", '1', $"state = 'running', collection_deadline_at = {open}", null),
        ];
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(
            world, "windows", "active", [.. cases.Select(c => (c.Key, c.Fill))]);
        var policy = await ReleaseAggregationTests.PolicyAsync(_fixture, world, 'c');
        foreach (var (key, fill, assignments, _) in cases)
        {
            var run = await BoundRunAsync(world, release, key, fill);
            await FreezeAsync(_fixture, world.Database, world.Org, run, 1);
            await EvaluateAsync(_fixture, world, run, policy, new SeededEvaluation(1));
            await SetRunAsync(_fixture, world.Database, run, "late_window_minutes = 60, " + assignments);
        }

        await ReleaseAggregationTests.AggregateAsync(world, release);

        var answer = await ReadReleaseAsync(world, release);

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        foreach (var (key, _, _, lateUntil) in cases)
        {
            Served(answer, key).LateUntil.ShouldBe(lateUntil, key);
        }
    }

    /// <summary>
    /// The served statement inside one transaction, where <c>now()</c> does not move: the window is open at its exact end
    /// and closed one microsecond later.
    /// </summary>
    [Theory]
    [InlineData("complete", "completed_at", 1, true)]
    [InlineData("complete", "completed_at", 0, true)]
    [InlineData("complete", "completed_at", -1, false)]
    [InlineData("incomplete", "collection_deadline_at", 1, true)]
    [InlineData("incomplete", "collection_deadline_at", 0, true)]
    [InlineData("incomplete", "collection_deadline_at", -1, false)]
    [InlineData("canceled", "collection_deadline_at", 1, false)]
    [InlineData("canceled", "collection_deadline_at", 0, false)]
    [InlineData("canceled", "collection_deadline_at", -1, false)]
    public async Task ServedStatement_ClosesTheWindowAfterItsExactEnd(
        string state,
        string instantColumn,
        int microsecondsLeft,
        bool open)
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var run = await ReleaseIntegrationTests.RunWithAsync(world, ReleaseIntegrationTests.Components(("web", 'a')));
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = await _fixture.OpenSuperuserAsync(world.Database);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var arrange = new NpgsqlCommand(
            $"""
            set local session_replication_role = replica;
            update public.run
               set state = '{state}', late_window_minutes = 60,
                   {instantColumn} = now() - interval '60 minutes' + interval '{microsecondsLeft} microseconds'
             where id = '{run}';
            """,
            connection,
            transaction))
        {
            await arrange.ExecuteNonQueryAsync(cancellationToken);
        }

        await using var clock = new NpgsqlCommand("select now()", connection, transaction);
        var now = new DateTimeOffset((DateTime)(await clock.ExecuteScalarAsync(cancellationToken))!);
        await using var served = new NpgsqlCommand(EvidenceFreshnessSql.Facts, connection, transaction);
        served.Parameters.AddWithValue("org_id", world.Org);
        served.Parameters.Add(new NpgsqlParameter("release_id", NpgsqlDbType.Uuid) { Value = DBNull.Value });
        served.Parameters.AddWithValue("uses", $$"""[{"run_id":"{{run}}","component_key":null,"evidence_revision":null}]""");

        await using var reader = await served.ExecuteReaderAsync(cancellationToken);
        (await reader.ReadAsync(cancellationToken)).ShouldBeTrue();
        var column = reader.GetOrdinal("LateUntil");
        DateTimeOffset? lateUntil = await reader.IsDBNullAsync(column, cancellationToken)
            ? null
            : await reader.GetFieldValueAsync<DateTimeOffset>(column, cancellationToken);

        lateUntil.ShouldBe(open ? now.AddMicroseconds(microsecondsLeft) : null);
    }
}
