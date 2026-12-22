using System.Text.Json;
using Evidgate.Modules.Catalog.Contracts;
using Evidgate.Modules.Evidence.Application;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Imported identities as report ingest leaves them: creation once per key, hostile names stored or counted, and the two
/// overflow bounds counted rather than failed.
/// </summary>
[Trait("Category", "Docker")]
public sealed class CaseImportReportIngestTests(PostgresTenancyFixture fixture, SeaweedFsStore store, TenancyHostPool hosts)
    : IClassFixture<SeaweedFsStore>, IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture = fixture;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private Task<CaseImportWorld> StartAsync() => CaseImportWorld.StartAsync(_fixture, hosts, store);

    [Fact]
    public async Task Report_ThreeUnknownTests_CreatesThreeRowsOnce()
    {
        await using var world = await StartAsync();
        var xml = CaseImportWorld.Junit(("suite", "one"), ("suite", "two"), ("suite", "three"));

        var (_, first) = await world.IngestAsync(xml);

        first.Status.ShouldBe(ParseRawReportOutcome.Parsed);
        var rows = await world.RowsAsync();
        rows.Count.ShouldBe(3);
        rows.Select(row => row.Name).ShouldBe(["one", "two", "three"], ignoreOrder: true);
        rows.ShouldAllBe(row => row.State == "unmapped" && row.ProducerId == CaseImportWorld.Producer && row.SuiteKey == "suite");
        (await world.CountAsync("case_import_identity", $"first_seen_run_id = '{world.RunId:D}'")).ShouldBe(3);

        var (_, again) = await world.IngestAsync(xml);
        again.Status.ShouldBe(ParseRawReportOutcome.Parsed);
        (await world.RowsAsync()).Select(row => row.Id).ShouldBe(rows.Select(row => row.Id));

        var laterRun = await RunRowSeeder.SeedRunAsync(_fixture, world.Database, world.Org);
        await _fixture.ExecuteAsync(world.Database, $"update public.run set state = 'queued' where id = '{laterRun:D}'");
        var (_, later) = await world.IngestAsync(xml, laterRun);
        later.Status.ShouldBe(ParseRawReportOutcome.Parsed);
        var afterLater = await world.RowsAsync();
        afterLater.Select(row => row.Id).ShouldBe(rows.Select(row => row.Id));
        (await world.CountAsync("case_import_identity", $"first_seen_run_id <> '{world.RunId:D}'")).ShouldBe(0);
    }

    [Fact]
    public async Task Report_TwoWorkersInParallel_CreateNoneTwice()
    {
        await using var world = await StartAsync();
        var xml = CaseImportWorld.Junit(("suite", "one"), ("suite", "two"), ("suite", "three"));

        var (_, seed) = await world.IngestAsync(xml);
        seed.Status.ShouldBe(ParseRawReportOutcome.Parsed);
        var first = await world.SeedArtifactAsync(System.Text.Encoding.UTF8.GetBytes(xml));
        var second = await world.SeedArtifactAsync(System.Text.Encoding.UTF8.GetBytes(xml));
        var reported = await Task.WhenAll(world.ParseAsync(first), world.ParseAsync(second));

        reported.ShouldAllBe(outcome => outcome.Status == ParseRawReportOutcome.Parsed);
        var rows = await world.RowsAsync();
        rows.Count.ShouldBe(3);

        var identity = new ObservedCaseIdentity("suite", "four");
        var concurrent = await Task.WhenAll(world.RecordAsync(identity), world.RecordAsync(identity));
        concurrent.ShouldAllBe(dropped => dropped == 0);
        var after = await world.RowsAsync();
        after.Count.ShouldBe(4);
        after.Count(row => row.Name == "four").ShouldBe(1);
    }

    [Fact]
    public async Task HostileNames_ControlCharsAndMarkupAndOversize_AreStoredSafelyOrCountedDropped()
    {
        await using var world = await StartAsync();
        var overlong = new string('n', 600);
        var huge = new string('h', 1_000_000);
        var xml = "<?xml version=\"1.0\" encoding=\"utf-8\"?><testsuites><testsuite name=\"pytest\" tests=\"6\">"
            + "<testcase classname=\"suite\" name=\"line&#10;break\"/>"
            + "<testcase classname=\"suite\" name=\"tab&#9;x\"/>"
            + "<testcase classname=\"suite\" name=\"&lt;script&gt;alert(1)&lt;/script&gt;\"/>"
            + $"<testcase classname=\"suite\" name=\"{overlong}\"/>"
            + $"<testcase classname=\"suite\" name=\"{huge}\"/>"
            + "<testcase classname=\"suite\" name=\"ok\"/>"
            + "</testsuite></testsuites>";

        var (artifact, outcome) = await world.IngestAsync(xml);

        outcome.Status.ShouldBe(ParseRawReportOutcome.Parsed);
        var rows = await world.RowsAsync();
        rows.Select(row => row.Name).ShouldBe(["<script>alert(1)</script>", "ok"], ignoreOrder: true);
        rows.ShouldAllBe(row => row.State == "unmapped" && row.SuiteKey == "suite");
        (await world.DiscrepanciesAsync(artifact)).ShouldContain("\"identity_dropped\"");
        (await DroppedCountAsync(world, artifact)).ShouldBe(4);
        (await world.CountAsync("case_import_identity")).ShouldBe(2);
    }

    [Fact]
    public async Task Report_PerReportCap_Creates1000AndCountsTheRestAsDropped()
    {
        await using var world = await StartAsync();
        var cases = Enumerable.Range(0, 1005).Select(index => ("suite", $"n{index:D4}")).ToArray();

        var (artifact, outcome) = await world.IngestAsync(CaseImportWorld.Junit(cases));

        outcome.Status.ShouldBe(ParseRawReportOutcome.Parsed);
        (await world.CountAsync("case_import_identity")).ShouldBe(CaseImportLimits.MaxNewPerReport);
        (await DroppedCountAsync(world, artifact)).ShouldBe(5);
        (await world.CountAsync("raw_report", $"artifact_id = '{artifact:D}'")).ShouldBe(1);
    }

    [Fact]
    public async Task Reprocess_SameArtifactAboveTheCap_RecordsNothingMoreAndKeepsTheStoredReport()
    {
        await using var world = await StartAsync();
        var cases = Enumerable.Range(0, CaseImportLimits.MaxNewPerReport + 5).Select(index => ("suite", $"again-{index:D4}")).ToArray();
        var (artifact, _) = await world.IngestAsync(CaseImportWorld.Junit(cases));
        var discrepancies = await world.DiscrepanciesAsync(artifact);

        var reprocessed = await world.ParseAsync(artifact);

        reprocessed.Status.ShouldBe(ParseRawReportOutcome.Parsed);
        (await world.CountAsync("case_import_identity")).ShouldBe(CaseImportLimits.MaxNewPerReport);
        (await world.DiscrepanciesAsync(artifact)).ShouldBe(discrepancies);
    }

    [Fact]
    public async Task Report_PendingCapOverflow_InsertsUpToBoundAndCountsTheRestAsDropped()
    {
        await using var world = await StartAsync();
        var existing = CaseImportLimits.MaxPendingPerProject - 2;
        await _fixture.ExecuteAsync(
            world.Database,
            "insert into public.case_import_identity (id, org_id, project_id, producer_id, suite_key, name_hash, display_name, first_seen_run_id) "
            + $"select gen_random_uuid(), '{world.Org:D}', '{world.Project:D}', 'pytest-junitxml', 'seed', "
            + "'sha256:' || lpad(to_hex(g), 64, '0'), 'seed' || g, "
            + $"'{world.RunId:D}' from generate_series(1, {existing}) g");

        var identities = Enumerable.Range(0, 5).Select(index => new ObservedCaseIdentity("suite", $"overflow-{index}")).ToArray();
        var dropped = await world.RecordAsync(identities);

        dropped.ShouldBe(3);
        (await world.CountAsync("case_import_identity")).ShouldBe(CaseImportLimits.MaxPendingPerProject);
        (await world.RowsAsync()).Count(row => row.Name.StartsWith("overflow-", StringComparison.Ordinal)).ShouldBe(2);
    }

    private static async Task<int> DroppedCountAsync(CaseImportWorld world, Guid artifactId)
    {
        var json = await world.DiscrepanciesAsync(artifactId);
        using var document = JsonDocument.Parse(json);
        foreach (var item in document.RootElement.EnumerateArray())
        {
            if (item.GetProperty("code").GetString() == "identity_dropped")
            {
                return item.GetProperty("count").GetInt32();
            }
        }

        return 0;
    }
}
