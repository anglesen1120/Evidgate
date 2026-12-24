using System.Net;
using System.Text.Json;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>Publishing the release-evidence members of a policy body through the real host.</summary>
public sealed partial class PolicyEndpointTests
{
    [Fact]
    public async Task ManualSelector_Validated()
    {
        await using var world = await StartAsync();
        var id = Guid.CreateVersion7();

        var manual = await CreateAsync(
            world, $$$"""{"release_evidence":"manual","manual_required":{"requirement_ids":["{{{id}}}"],"min_priority":"high"}}""");
        manual.Status.ShouldBe(HttpStatusCode.Created, manual.ErrorMessage);

        var absent = await CreateAsync(world, """{"flaky_budget":1}""");
        var explicitDefault = await CreateAsync(world, """{"flaky_budget":1,"release_evidence":"automated"}""");
        absent.Status.ShouldBe(HttpStatusCode.Created, absent.ErrorMessage);
        explicitDefault.Status.ShouldBe(HttpStatusCode.OK, explicitDefault.ErrorMessage);
        explicitDefault.Id().ShouldBe(absent.Id());
        explicitDefault.Body.GetProperty("body").TryGetProperty("release_evidence", out _).ShouldBeFalse();

        foreach (var refused in new[]
        {
            """{"release_evidence":"manually"}""",
            """{"manual_required":{"feature_node_ids":["node-1"]}}""",
            """{"manual_required":{"min_priority":"urgent"}}""",
        })
        {
            var answer = await CreateAsync(world, refused);
            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, refused);
            answer.ErrorCode.ShouldBe("policy_invalid", refused);
        }

        var unknown = await CreateAsync(world, """{"manual_required":{"case_ids":[]}}""");
        unknown.ErrorCode.ShouldBe("policy_unknown_field");
        Detail(unknown).GetProperty("path").GetString().ShouldBe("/manual_required/case_ids");

        var ids = string.Join(",", Enumerable.Range(0, 1001).Select(_ => $"\"{Guid.CreateVersion7()}\""));
        var tooMany = await CreateAsync(world, $$$"""{"manual_required":{"feature_node_ids":[{{{ids}}}]}}""");
        tooMany.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        Detail(tooMany).GetProperty("path").GetString().ShouldBe("/manual_required/feature_node_ids");
        Detail(tooMany).GetProperty("reason").GetString().ShouldBe("too_many_items");

        (await RevisionCountAsync(world)).ShouldBe(2);
    }
}
