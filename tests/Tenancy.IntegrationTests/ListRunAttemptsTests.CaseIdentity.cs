using System.Net;
using System.Text.Json;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Each attempt row names its case twice: <c>case_id</c> is the server's <c>test_case.id</c> and
/// <c>annotation_id</c> the id in the customer's test file. Both reads that carry attempt rows answer both.
/// </summary>
public sealed partial class ListRunAttemptsTests
{
    [Fact]
    public async Task ListRunAttempts_AndRunDetail_AnswerTheAnnotationIdOfEachRowsCase()
    {
        await using var world = await StartAsync();
        var plan = await SeedPlanAsync(world, 2);
        await InsertAttemptsAsync(
            world,
            plan.RunId,
            [.. plan.Executions.Select(execution => new Attempt(execution.ExecutionKey, execution.CaseId, 1, "passed"))]);
        var annotations = (await _fixture.ColumnAsync<string>(
                world.Database,
                $"select id::text || '|' || annotation_id::text from public.test_case where org_id = '{world.Org}'"))
            .Select(row => row.Split('|'))
            .ToDictionary(part => Guid.Parse(part[0]), part => Guid.Parse(part[1]));

        var listed = await GetAsync(world, plan.RunId);
        var detail = await world.Client.SendAsync(HttpMethod.Get, $"/v1/runs/{plan.RunId}", world.Admin);

        listed.Status.ShouldBe(HttpStatusCode.OK, listed.ErrorMessage);
        detail.Status.ShouldBe(HttpStatusCode.OK, detail.ErrorMessage);
        foreach (var items in new[] { Items(listed), detail.Body.GetProperty("executions_page").GetProperty("items") })
        {
            var rows = items.EnumerateArray().ToList();
            rows.Select(row => row.GetProperty("case_id").GetGuid()).Order()
                .ShouldBe(plan.Executions.Select(execution => execution.CaseId).Order());
            foreach (var row in rows)
            {
                var caseId = row.GetProperty("case_id").GetGuid();
                annotations[caseId].ShouldNotBe(caseId);
                row.GetProperty("annotation_id").GetGuid().ShouldBe(annotations[caseId]);
            }
        }
    }
}
