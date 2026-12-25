using Evidgate.Modules.Policy.Application.Evaluation;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Quarantine, waiver and critical-case inputs name a case by the server's <c>test_case.id</c>, not by the
/// <c>annotation_id</c> in the test file. Every run here is created through the API (the real planner, execution keys
/// over annotation ids) and each case has an annotation id of its own, so an input that matched on the wrong id of
/// the case would land on nothing, and one that matched the wrong case would land on the other.
/// </summary>
public sealed partial class EvaluationTaskTests
{
    private const string InOneHour = "now() + interval '1 hour'";

    /// <summary>
    /// The world's two cases in the order the matrix picks its failing case: the first fails, the second passes.
    /// Each has an annotation id that differs from its server id.
    /// </summary>
    private async Task<(Guid Failing, Guid Passing)> TwoCasesAsync(RunCreationTests.World world)
    {
        await using var connection = await OwnerAsync(world);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            select id, annotation_id
              from public.test_case
             where org_id = @org_id and project_id = @project_id
             order by name, id
            """;
        command.Parameters.AddWithValue("org_id", world.Org);
        command.Parameters.AddWithValue("project_id", world.Project);

        var cases = new List<Guid>();
        await using var rows = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        while (await rows.ReadAsync(TestContext.Current.CancellationToken))
        {
            rows.GetGuid(0).ShouldNotBe(rows.GetGuid(1), "the test needs a case whose server id differs from its file id");
            cases.Add(rows.GetGuid(0));
        }

        cases.Count.ShouldBe(2);
        return (cases[0], cases[1]);
    }

    private static string CriticalBody(Guid caseId) => $$"""{"critical_cases":["{{caseId}}"]}""";

    [Fact]
    public async Task Evaluate_QuarantineNamingAServerCaseId_ExcludesOnlyThatCasesFailure()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var (failing, passing) = await TwoCasesAsync(world);
        var token = TestContext.Current.CancellationToken;
        var seed = await SeedMatrixAsync(world, MatrixRow("M1") with { FirstCaseStatus = "failed" });
        (await FirstPlannedCaseAsync(world, seed.RunId)).FirstId.ShouldBe(failing);

        // An entry for the passing case leaves the failing one gating, and nothing is reported as excluded.
        await InsertQuarantineAsync(world, seed, "active", InOneHour, passing);
        var gated = await EvaluateAsync(world, seed, EvaluationMode.Shadow, token);

        gated.Decision.ShouldBe("FAIL");
        gated.QuarantinedCases.ShouldBeEmpty();
        gated.Reasons.ShouldContain("required_assertion_failed");
        gated.Reasons.ShouldNotContain("quarantined_case_failed");

        // An entry for the failing case excludes its failure, and only that case is listed.
        await InsertQuarantineAsync(world, seed, "active", InOneHour, failing);
        var excluded = await EvaluateAsync(world, seed, EvaluationMode.Live, token);

        excluded.Decision.ShouldBe("PASS");
        excluded.QuarantinedCases.ShouldBe([failing]);
        excluded.Reasons.ShouldContain("quarantined_case_failed");
    }

    [Fact]
    public async Task Evaluate_CaseWaiverNamingAServerCaseId_AnnotatesOnlyWhenThatCaseFails()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var (failing, passing) = await TwoCasesAsync(world);
        var token = TestContext.Current.CancellationToken;
        var seed = await SeedMatrixAsync(world, MatrixRow("M1") with { FirstCaseStatus = "failed" });
        (await FirstPlannedCaseAsync(world, seed.RunId)).FirstId.ShouldBe(failing);

        // A waiver of the passing case waives nothing that gates.
        await InsertWaiverAsync(world, seed, "approved", InOneHour, target: passing);
        var unwaived = await EvaluateAsync(world, seed, EvaluationMode.Shadow, token);

        unwaived.Decision.ShouldBe("FAIL");
        unwaived.Reasons.ShouldContain("required_assertion_failed");
        unwaived.Reasons.ShouldNotContain("waiver_approved");

        // A waiver of the failing case annotates its failure, and the decision stays FAIL.
        await InsertWaiverAsync(world, seed, "approved", InOneHour, target: failing);
        var waived = await EvaluateAsync(world, seed, EvaluationMode.Live, token);

        waived.Decision.ShouldBe("FAIL");
        waived.Reasons.ShouldContain("waiver_approved");
    }

    /// <summary>
    /// The first case fails and is quarantined under a policy naming one case critical: critical keeps that case's
    /// failure gating, so only naming the failing case itself takes the exemption away.
    /// </summary>
    [Theory]
    [InlineData(false, "PASS")]
    [InlineData(true, "FAIL")]
    public async Task Evaluate_CriticalCasesNamingAServerCaseId_RemoveTheQuarantineOfThatCaseOnly(
        bool namesTheFailingCase, string decision)
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var (failing, passing) = await TwoCasesAsync(world);
        var body = CriticalBody(namesTheFailingCase ? failing : passing);
        var seed = await SeedMatrixAsync(world, MatrixRow("M1") with { Body = _ => body, FirstCaseStatus = "failed" });
        (await FirstPlannedCaseAsync(world, seed.RunId)).FirstId.ShouldBe(failing);
        await InsertQuarantineAsync(world, seed, "active", InOneHour, failing);

        var record = await EvaluateAsync(world, seed, EvaluationMode.Live, TestContext.Current.CancellationToken);

        Guid[] excluded = namesTheFailingCase ? [] : [failing];
        record.Decision.ShouldBe(decision);
        record.QuarantinedCases.ShouldBe(excluded);
        record.Reasons.Contains("required_assertion_failed").ShouldBe(namesTheFailingCase);
    }
}
