using System.Globalization;
using System.Net;
using System.Text.Json;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>Boundary and negative checks the create-run matrix needs beyond the main flows.</summary>
[Trait("Category", "Docker")]
public sealed partial class ManualRunCreateTests
{
    /// <summary>Distinct requirement ids accept 50 and refuse 51; distinct case ids refuse 501 at the shape boundary.</summary>
    [Fact]
    public async Task Create_SelectionIdCaps_50RequirementsAccepted_51And501CasesRefused()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var approved = await world.CreateCaseAsync(world.Item, "Cap case");
        var reqIds = Enumerable.Range(0, 50).Select(_ => Guid.CreateVersion7()).ToArray();
        var requirementRows = string.Join(",\n", reqIds.Select((id, index) => string.Create(
            CultureInfo.InvariantCulture,
            $"('{id:D}', '{world.Org:D}', '{world.Project:D}', 'user_story', 'Cap requirement {index}', 1)")));
        var versionRows = string.Join(",\n", reqIds.Select(id => string.Create(
            CultureInfo.InvariantCulture,
            $"(gen_random_uuid(), '{world.Org:D}', '{world.Project:D}', '{id:D}', 1, 'Cap body', 'sha256:' || repeat('d', 64), 'manual')")));
        await world.ExecuteAsync($"""
            insert into public.requirement (id, org_id, project_id, kind, title, head_version_no) values
            {requirementRows};
            insert into public.requirement_version
                (id, org_id, project_id, requirement_id, version_no, body, content_hash, source) values
            {versionRows};
            insert into public.requirement_link
                (id, org_id, project_id, requirement_id, requirement_version_id, manual_test_case_id)
            select gen_random_uuid(), v.org_id, v.project_id, v.requirement_id, v.id, '{approved:D}'
              from public.requirement_version v
             where v.requirement_id = '{reqIds[0]:D}';
            """);

        var atFifty = await world.CreateRunAsync(new
        {
            name = "Fifty requirements",
            build_label = "v1",
            selection = new { requirement_ids = reqIds },
        });
        atFifty.Status.ShouldBe(HttpStatusCode.Created, atFifty.ErrorMessage);
        atFifty.Body.GetProperty("cases").GetArrayLength().ShouldBe(1);

        var overFifty = await world.CreateRunAsync(new
        {
            name = "Fifty one requirements",
            build_label = "v1",
            selection = new { requirement_ids = reqIds.Append(Guid.CreateVersion7()).ToArray() },
        });
        overFifty.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        overFifty.ErrorCode.ShouldBe("request_invalid");
        overFifty.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
            detail.GetProperty("path").GetString() == "/selection/requirement_ids"
            && detail.GetProperty("reason").GetString() == "out_of_range");

        var overCases = await world.CreateRunAsync(new
        {
            name = "Five hundred one cases",
            build_label = "v1",
            selection = new { case_ids = Enumerable.Range(0, 501).Select(_ => Guid.CreateVersion7()).ToArray() },
        });
        overCases.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        overCases.ErrorCode.ShouldBe("request_invalid");
        overCases.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
            detail.GetProperty("path").GetString() == "/selection/case_ids"
            && detail.GetProperty("reason").GetString() == "out_of_range");

        (await world.CountRunsAsync()).ShouldBe(1, "only the 50-requirement request creates a run");
        TestContext.Current.TestOutputHelper?.WriteLine(
            "selection caps: 50 distinct requirements=201 pinned=1; 51 requirements=422 out_of_range; 501 case ids=422 out_of_range; runs=1");
    }

    /// <summary>A one-character build label is stored, while empty, blank and control-character labels are refused.</summary>
    [Fact]
    public async Task Create_BuildLabel_MinimumAccepted_EmptyAndControlRefused()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var approved = await world.CreateCaseAsync(world.Item, "Label case");
        var selection = new { case_ids = new[] { approved } };

        var minimum = await world.CreateRunAsync(new { name = "Minimum label", build_label = "x", selection });
        minimum.Status.ShouldBe(HttpStatusCode.Created, minimum.ErrorMessage);

        var empty = await world.CreateRunAsync(new { name = "Empty label", build_label = "   ", selection });
        empty.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        empty.ErrorCode.ShouldBe("request_invalid");
        empty.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
            detail.GetProperty("path").GetString() == "/build_label"
            && detail.GetProperty("reason").GetString() == "required");

        var control = await world.CreateRunAsync(new { name = "Control label", build_label = "v1\tbuild", selection });
        control.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        control.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
            detail.GetProperty("path").GetString() == "/build_label"
            && detail.GetProperty("reason").GetString() == "invalid_text");

        (await world.CountRunsAsync()).ShouldBe(1);
        TestContext.Current.TestOutputHelper?.WriteLine(
            "build_label minimum: 'x'=201; blank=422 required; tab=422 invalid_text; runs=1");
    }
}
