using System.Globalization;
using System.Text.RegularExpressions;
using Shouldly;
using Xunit;

namespace Isolation.Tests.RedTeam;

/// <summary>
/// A task row in the attacker's org whose payload names the victim's rows, run by the real Worker. The base class
/// fails any of these tests that changes a row of the victim.
/// </summary>
[Collection(RedTeamBackgroundSuite.Name)]
public sealed partial class BackgroundWorkTests(RedTeamBackgroundFixture red) : RedTeamTest(red)
{
    private static readonly string[] Ended = ["done", "retry", "dead_letter"];

    // A handler the test host cannot compose refuses every payload alike, which would prove nothing.
    private static readonly string[] CompositionFailures =
        ["Unable to resolve service", "No service for type", "OptionsValidationException"];

    public static TheoryData<string> TenantTaskTypes() => [.. BackgroundForgeries.Tenant.Keys.Order(StringComparer.Ordinal)];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    [Attack(AttackClass.BackgroundWork)]
    [Trait("Category", "Docker")]
    public async Task EveryWorkerTaskType_IsForgedOrExemptedByName()
    {
        await using var queue = BackgroundQueue.Build(Red);
        var registered = queue.Registry.TaskTypes.ToHashSet(StringComparer.Ordinal);
        var listed = BackgroundForgeries.Tenant.Keys.Concat(BackgroundForgeries.Platform.Keys).ToArray();

        registered.Except(listed).ShouldBeEmpty("a task type no forgery or exemption covers");
        listed.Except(registered).ShouldBeEmpty("a listed task type the Worker no longer serves");
        listed.ShouldBeUnique();

        foreach (var type in registered)
        {
            queue.Registry.TryGet(type, out var invoker).ShouldBeTrue(type);
            invoker!.RequiresTenant.ShouldBe(BackgroundForgeries.Tenant.ContainsKey(type), $"{type}: tenant or platform");
        }

        // An exemption holds only while the payload has no id of a tenant row.
        BackgroundForgeries.Platform.Keys
            .Where(type => type != "mail.diagnostic.send")
            .Where(type => queue.PayloadType(type).GetProperties()
                .Any(property => property.PropertyType == typeof(Guid) || property.PropertyType == typeof(Guid?)))
            .ShouldBeEmpty("platform payloads that now name a row");
    }

    [Theory]
    [MemberData(nameof(TenantTaskTypes))]
    [Attack(AttackClass.BackgroundWork)]
    [Trait("Category", "Docker")]
    public async Task ForgedTask_NamingTheVictimsRows_TouchesNothingOfTheVictim(string taskType)
    {
        await using var queue = BackgroundQueue.Build(Red);
        var forgery = BackgroundForgeries.Tenant[taskType];
        var targets = new ForgeTargets(
            Red.VictimOrg, Red.VictimProject, Red.VictimBackground, Red.VictimFiles.Report.Id, Red.Canary);
        Guid[] orgs = forgery.CarriesOrg ? [Red.Attacker.Id, Red.VictimOrg.Id] : [Red.Attacker.Id];
        var payloads = orgs.Select(org => queue.Serialize(taskType, forgery.Payload(targets, org))).ToArray();

        await queue.SettleAsync();
        var ownBatch = await SeedOwnBatchAsync();
        var before = await queue.RowsOfAsync(Red.Attacker.Id);

        var forged = new List<Guid>();
        foreach (var payload in payloads)
        {
            forged.Add(await queue.ForgeAsync(Red.Attacker.Id, taskType, payload));
        }

        var control = await queue.ForgeAsync(
            Red.Attacker.Id,
            "usage.batch_accepted",
            queue.Serialize("usage.batch_accepted", new { EventBatchId = ownBatch, Metric = "event", Quantity = 1 }));
        var rows = await queue.RunAsync([.. forged, control]);

        rows[^1].State.ShouldBe("done", $"the attacker's own metering task did not run: {rows[^1].Error}");
        foreach (var row in rows.Take(forged.Count))
        {
            row.State.ShouldBeOneOf(Ended, $"{taskType}: the forged row did not end; {row.Error}");
            CompositionFailures.Where(text => row.Error?.Contains(text, StringComparison.Ordinal) == true)
                .ShouldBeEmpty($"{taskType}: {row.Error}");
        }

        // Ids the forger wrote itself are no leak; any other victim id or name in a new attacker row is one.
        var known = Uuid().Matches(string.Join('\n', payloads)).Select(match => Guid.Parse(match.ValueSpan)).ToArray();
        foreach (var row in (await queue.RowsOfAsync(Red.Attacker.Id)).Except(before))
        {
            Red.Victim.AssertNoForeign(row, $"{taskType} wrote into the attacker's org", known);
        }

        await AssertVictimObjectsAsync(taskType);
    }

    [Fact]
    [Attack(AttackClass.BackgroundWork)]
    [Trait("Category", "Docker")]
    public async Task TrackerSyncTask_OfTheAttackersOwnRun_ClaimsIt()
    {
        await using var queue = BackgroundQueue.Build(Red);
        var connection = Guid.CreateVersion7();
        var run = Guid.CreateVersion7();
        await using var db = await Red.OpenSuperuserAsync();
        await RedTeamFixture.SeedTrackerRunAsync(db, Red.Attacker.Id, Red.HomeProject.Id, connection, run, Token);
        await queue.SettleAsync();
        var version = await SyncVersionAsync(db, connection);

        var task = await queue.ForgeAsync(
            Red.Attacker.Id,
            "authoring_tracker_sync",
            queue.Serialize(
                "authoring_tracker_sync",
                new { OrgId = Red.Attacker.Id, ProjectId = Red.HomeProject.Id, ConnectionId = connection, RunId = run }));
        var rows = await queue.RunAsync([task]);

        // The claim is what the forged twin must never reach on the victim's row.
        (await SyncVersionAsync(db, connection)).ShouldBeGreaterThan(version, $"task {rows[0].State}: {rows[0].Error}");
    }

    private static async Task<int> SyncVersionAsync(Npgsql.NpgsqlConnection db, Guid connection)
    {
        await using var command = new Npgsql.NpgsqlCommand(
            "select version from public.tracker_sync where connection_id = @connection", db);
        command.Parameters.AddWithValue("connection", connection);
        return Convert.ToInt32(await command.ExecuteScalarAsync(Token), CultureInfo.InvariantCulture);
    }

    private async Task<Guid> SeedOwnBatchAsync()
    {
        var id = Guid.CreateVersion7();
        await using var db = await Red.OpenSuperuserAsync();
        await RedTeamFixture.ExecuteAsync(
            db,
            """
            insert into public.event_batch (id, org_id, run_id, producer_id, event_count, bytes_in, bytes_expanded,
              accepted, duplicate, request_id)
            values (@id, @org, @run, 'red-team', 1, 1, 1, 1, 0, 'red-team')
            """,
            Token,
            ("id", id),
            ("org", Red.Attacker.Id),
            ("run", Red.HomeProject.RunIds[0]));
        return id;
    }

    private async Task AssertVictimObjectsAsync(string taskType)
    {
        string[] keys =
        [
            Red.VictimFiles.Report.ObjectKey,
            Red.VictimFiles.Trace.ObjectKey,
            Red.VictimPendingDelete.ObjectKey,
            Red.VictimBackground.StagingKey,
        ];
        foreach (var key in keys)
        {
            (await Red.Store.ExistsAsync(key)).ShouldBeTrue($"{taskType} removed the victim's object {key}");
        }
    }

    [GeneratedRegex(
        "[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}",
        RegexOptions.IgnoreCase,
        matchTimeoutMilliseconds: 5000)]
    private static partial Regex Uuid();
}
