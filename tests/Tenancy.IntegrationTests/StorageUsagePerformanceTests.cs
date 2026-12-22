using System.Diagnostics;
using Evidgate.Modules.Evidence.Infrastructure.Persistence;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The roll-up's cost against 10,000 artifacts in one project: the number of commands issued is the same constant
/// as for a tiny project, and the measure query is served by the artifact state index rather than a sequential
/// scan. The plan is printed so a green run keeps the evidence.
/// </summary>
[Trait("Category", "Docker")]
public sealed class StorageUsagePerformanceTests(PostgresTenancyFixture fixture, ITestOutputHelper output)
{
    private const int ArtifactCount = 10_000;

    [Fact]
    public async Task StorageUsageRollup_TenThousandArtifacts_BoundedStatementsAndIndexedPlan()
    {
        var commands = new List<(string? Database, string? Text)>();
        var gate = new object();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Npgsql",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (activity.OperationName != "Npgsql.Command")
                {
                    return;
                }

                lock (gate)
                {
                    commands.Add((
                        activity.GetTagItem("db.namespace") as string,
                        activity.GetTagItem("db.query.text") as string));
                }
            },
        };
        ActivitySource.AddActivityListener(listener);

        await using var world = await StorageUsageWorld.StartAsync(fixture);
        var seeded = await world.SeedOrgAsync("perf", projects: 2);
        var (org, big, small) = (seeded.Org, seeded.Projects[0], seeded.Projects[1]);
        await world.SeedReadyBulkAsync(org, big, seeded.RunId, ArtifactCount, bytes: 100, "2026-02-01T00:00:00Z");
        await world.SeedReadyBulkAsync(org, small, seeded.RunId, 5, bytes: 100, "2026-02-01T00:00:00Z");

        var smallStatements = await CountCommandsAsync(async () => await world.InvokeProjectAsync(org, small));
        var bigStatements = await CountCommandsAsync(async () => await world.InvokeProjectAsync(org, big));

        bigStatements.ShouldBeGreaterThan(0, "the capture saw the roll-up's commands");
        bigStatements.ShouldBe(smallStatements, "the statement count does not grow with the artifact count");
        bigStatements.ShouldBeLessThanOrEqualTo(120);
        (await world.DailyRowsAsync(org, big)).Count.ShouldBe(7);
        output.WriteLine($"roll-up commands: small project {smallStatements}, 10,000-artifact project {bigStatements}");

        var measureSql = StorageUsageSql.Measure
            .Replace("@org_id", $"'{org:D}'", StringComparison.Ordinal)
            .Replace("@project_id", $"'{big:D}'", StringComparison.Ordinal)
            .Replace("@day_start", "timestamptz '2026-02-27T00:00:00Z'", StringComparison.Ordinal)
            .Replace("@day_end", "timestamptz '2026-02-28T00:00:00Z'", StringComparison.Ordinal)
            .Replace("@month_start", "date '2026-02-01'", StringComparison.Ordinal)
            .Replace("@day", "date '2026-02-27'", StringComparison.Ordinal);
        var plan = await world.ExplainAsync(org, measureSql);
        var text = string.Join(Environment.NewLine, plan);
        output.WriteLine("EXPLAIN of the measure query over 10,000 artifacts:");
        output.WriteLine(text);
        text.ShouldContain("artifact_project_state_idx");
        text.ShouldNotContain("Seq Scan on artifact");

        async Task<int> CountCommandsAsync(Func<Task> run)
        {
            lock (gate)
            {
                commands.Clear();
            }

            await run().ConfigureAwait(false);
            lock (gate)
            {
                return commands.Count(command =>
                    command.Database == world.Database && command.Text is not null);
            }
        }
    }
}
