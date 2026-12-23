using System.Globalization;
using System.Net;
using System.Text.Json;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The create of a manual run (<c>POST /v1/projects/{p}/manual-runs</c>) through the real host and a real PostgreSQL:
/// the three selection modes pin the same versions once, refusals leave no row, the build label boundary is counted
/// in code points after NFC, and the permission matrix is the contract's.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class ManualRunCreateTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public ManualRunCreateTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) =>
        (_fixture, _hosts) = (fixture, hosts);

    /// <summary>AC1: one set of cases selected by node, by requirement or by id pins the same versions once each; a later edit leaves the run's detail alone.</summary>
    [Fact]
    public async Task Create_ThreeSelectionModes_PinTheSameVersionsOnce_AndAnEditLeavesTheRun()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var first = await world.CreateCaseAsync(world.Item, "Pay with a saved card");
        var second = await world.CreateCaseAsync(world.Item, "Pay with an invoice");
        var other = await world.CreateCaseAsync(world.OtherItem, "Order summary shows the total");

        await LinkRequirementAsync(world, item: world.Item);
        await LinkRequirementAsync(world, caseId: other);

        var byNode = Created(await world.CreateRunAsync(new
        {
            name = "Nightly",
            build_label = "v1.2.3",
            selection = new { feature_node_id = world.Node },
        }));
        var byRequirement = Created(await world.CreateRunAsync(new
        {
            name = "By requirement",
            build_label = "v1.2.3",
            selection = new { requirement_ids = new[] { world.Requirement, world.Requirement } },
        }));
        var byCases = Created(await world.CreateRunAsync(new
        {
            name = "By cases",
            build_label = "v1.2.3",
            selection = new { case_ids = new[] { other, first, second, other } },
        }));

        // Node order comes from the tree; requirement and case modes sort by the same code order, so all three agree.
        var expectedCases = new[] { first, second, other };
        foreach (var run in new[] { byNode, byRequirement, byCases })
        {
            run.Cases.Select(c => IdOf(c, "manual_test_case_id")).ShouldBe(expectedCases);
            run.Cases.Select(c => c.GetProperty("position").GetInt32()).ShouldBe([1, 2, 3]);
            run.Retired.ShouldBe(0);
            run.NotApproved.ShouldBe(0);
            run.Cases.Select(c => IdOf(c, "run_case_id")).Distinct().Count().ShouldBe(3);
        }

        var expectedVersions = byNode.Cases.Select(c => IdOf(c, "authoring_version_id")).ToArray();
        expectedVersions.Distinct().Count().ShouldBe(3);
        byRequirement.Cases.Select(c => IdOf(c, "authoring_version_id")).ShouldBe(expectedVersions);
        byCases.Cases.Select(c => IdOf(c, "authoring_version_id")).ShouldBe(expectedVersions);

        // Each pinned id is the case's latest version row (create + approve), not an arbitrary one.
        var latest = await world.ScalarAsync<long>($"""
            select count(*)
              from public.authoring_version v
             where v.org_id = '{world.Org:D}' and v.project_id = '{world.Project:D}'
               and v.entity_kind = 'manual_test_case'
               and v.entity_id in ('{first:D}', '{second:D}', '{other:D}')
               and v.id in ('{expectedVersions[0]:D}', '{expectedVersions[1]:D}', '{expectedVersions[2]:D}')
            """);
        latest.ShouldBe(3);

        TestContext.Current.TestOutputHelper?.WriteLine(
            $"AC1: node/requirement/case modes pinned versions {string.Join(',', expectedVersions.Select(id => id.ToString("D")))} " +
            $"at positions 1..3 in order {string.Join(',', expectedCases.Select(id => id.ToString("D")))}");

        // A later edit appends a version through the route; the run keeps reading the pinned one.
        var before = await world.GetRunAsync(byNode.RunId);
        before.Status.ShouldBe(HttpStatusCode.OK, before.ErrorMessage);
        var beforeText = before.Body.GetRawText();
        var beforeCase = before.Body.GetProperty("cases").EnumerateArray().First(c => IdOf(c, "manual_test_case_id") == first);
        var pinnedVersionId = IdOf(beforeCase, "authoring_version_id");
        var pinnedVersionNo = beforeCase.GetProperty("version_no").GetInt32();
        var pinnedContent = beforeCase.GetProperty("content").GetRawText();
        pinnedVersionNo.ShouldBe(2, "create and approve are two version rows");

        var editPath = string.Create(CultureInfo.InvariantCulture, $"/v1/projects/{world.Project:D}/authoring/manual-cases/{first:D}");
        var edited = await world.Client.SendAsync(
            HttpMethod.Patch,
            editPath,
            world.As(world.Admin),
            new { title = "Edited after the run" },
            NewKey(),
            "\"" + pinnedVersionNo.ToString(CultureInfo.InvariantCulture) + "\"");
        edited.Status.ShouldBe(HttpStatusCode.OK, edited.ErrorMessage);

        var after = await world.GetRunAsync(byNode.RunId);
        after.Status.ShouldBe(HttpStatusCode.OK, after.ErrorMessage);
        after.Body.GetRawText().ShouldBe(beforeText, "the whole detail of a pinned run is unchanged by a later case edit");
        var afterCase = after.Body.GetProperty("cases").EnumerateArray().First(c => IdOf(c, "manual_test_case_id") == first);
        IdOf(afterCase, "authoring_version_id").ShouldBe(pinnedVersionId);
        afterCase.GetProperty("version_no").GetInt32().ShouldBe(pinnedVersionNo);
        afterCase.GetProperty("content").GetRawText().ShouldBe(pinnedContent);
        afterCase.GetProperty("content").GetProperty("title").GetString().ShouldBe("Pay with a saved card");
        (await world.ScalarAsync<long>($"select count(*) from public.authoring_version where entity_kind = 'manual_test_case' and entity_id = '{first:D}'"))
            .ShouldBe(3, "the edit appended a third version the run does not read");
    }

    /// <summary>AC2: a foreign or sibling id, a deleted id and a draft release leave no run row.</summary>
    [Fact]
    public async Task Create_Refusals_LeaveNoRunRow()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var approved = await world.CreateCaseAsync(world.Item, "Pay with a saved card");
        var deletedNode = Guid.CreateVersion7();
        var deletedCase = Guid.CreateVersion7();
        await world.ExecuteAsync($"""
            insert into public.feature_node (id, org_id, project_id, kind, title, position, deleted_at)
            values ('{deletedNode:D}', '{world.Org:D}', '{world.Project:D}', 'module', 'Gone', 9, now());
            insert into public.manual_test_case
                (id, org_id, project_id, checklist_item_id, code, title, steps, priority, state, source, deleted_at)
            values ('{deletedCase:D}', '{world.Org:D}', '{world.Project:D}', '{world.Item:D}', 'GONE-001', 'Gone',
                    {ManualRunJson.NoSteps}::jsonb, 'high', 'approved', 'manual', now());
            """);

        var refusals = new (string Label, object Body, HttpStatusCode Status, string Code)[]
        {
            ("foreign node", Selection("feature_node_id", world.ForeignNode), HttpStatusCode.NotFound, "not_found"),
            ("sibling node", Selection("feature_node_id", world.SiblingNode), HttpStatusCode.NotFound, "not_found"),
            ("deleted node", Selection("feature_node_id", deletedNode), HttpStatusCode.NotFound, "not_found"),
            ("foreign requirement", Selection("requirement_ids", new[] { world.ForeignRequirement }), HttpStatusCode.NotFound, "not_found"),
            ("sibling requirement", Selection("requirement_ids", new[] { world.SiblingRequirement }), HttpStatusCode.NotFound, "not_found"),
            ("foreign case", Selection("case_ids", new[] { world.ForeignCase }), HttpStatusCode.NotFound, "not_found"),
            ("sibling case", Selection("case_ids", new[] { world.SiblingCase }), HttpStatusCode.NotFound, "not_found"),
            ("deleted case", Selection("case_ids", new[] { deletedCase }), HttpStatusCode.NotFound, "not_found"),
            ("mixed own and foreign case", Selection("case_ids", new[] { approved, world.ForeignCase }), HttpStatusCode.NotFound, "not_found"),
            ("foreign environment revision", WithEnvironment(approved, world.ForeignEnvironmentRevision), HttpStatusCode.NotFound, "not_found"),
            ("sibling environment revision", WithEnvironment(approved, world.SiblingEnvironmentRevision), HttpStatusCode.NotFound, "not_found"),
            ("foreign release", WithRelease(approved, world.ForeignRelease), HttpStatusCode.NotFound, "not_found"),
            ("sibling release", WithRelease(approved, world.SiblingRelease), HttpStatusCode.NotFound, "not_found"),
            ("draft release", WithRelease(approved, world.DraftRelease), HttpStatusCode.UnprocessableEntity, "release_not_active"),
        };

        foreach (var (label, body, status, code) in refusals)
        {
            var answer = await world.CreateRunAsync(body);
            answer.Status.ShouldBe(status, label);
            answer.ErrorCode.ShouldBe(code, label);
        }

        (await world.CountRunsAsync()).ShouldBe(0, "not one refusal may leave a manual_run row behind");
        (await world.ScalarAsync<long>(
            $"select count(*) from public.manual_run_case where org_id = '{world.Org:D}' and project_id = '{world.Project:D}'"))
            .ShouldBe(0, "not one refusal may leave a pinned case row behind");

        // The same ids in the visible project resolve: the world itself is valid.
        var accepted = await world.CreateRunAsync(WithRelease(approved, world.ActiveRelease));
        accepted.Status.ShouldBe(HttpStatusCode.Created, accepted.ErrorMessage);
        (await world.CountRunsAsync()).ShouldBe(1);
    }

    /// <summary>AC6b: build_label is 1..128 code points after NFC, so 128 composed and decomposed pass and 129 of either fail.</summary>
    [Fact]
    public async Task Create_BuildLabelBoundaries_CountCodePointsAfterNfc()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var approved = await world.CreateCaseAsync(world.Item, "Pay with a saved card");
        var composed = string.Concat(Enumerable.Repeat("\u00e9", 128));
        var decomposed = string.Concat(Enumerable.Repeat("e\u0301", 128));
        var composedOver = string.Concat(Enumerable.Repeat("\u00e9", 129));
        var decomposedOver = string.Concat(Enumerable.Repeat("e\u0301", 129));
        var selection = new { case_ids = new[] { approved } };

        foreach (var (label, labelText, expected) in new[]
        {
            ("128 composed", composed, HttpStatusCode.Created),
            ("128 decomposed", decomposed, HttpStatusCode.Created),
            ("129 composed", composedOver, HttpStatusCode.UnprocessableEntity),
            ("129 decomposed", decomposedOver, HttpStatusCode.UnprocessableEntity),
        })
        {
            var raw = JsonSerializer.Serialize(new { name = "Build boundary", build_label = labelText, selection });
            var answer = await world.CreateRunRawAsync(raw);
            answer.Status.ShouldBe(expected, $"{label}: {answer.ErrorMessage}");

            if (expected == HttpStatusCode.Created)
            {
                var read = await world.GetRunAsync(answer.Id("run_id"));
                read.Status.ShouldBe(HttpStatusCode.OK, read.ErrorMessage);
                read.Text("build_label").ShouldBe(composed, $"{label} stores the NFC form");
            }
            else
            {
                answer.ErrorCode.ShouldBe("request_invalid", label);
                answer.Body.GetProperty("error").GetProperty("details").EnumerateArray()
                    .ShouldContain(detail => detail.GetProperty("path").GetString() == "/build_label"
                        && detail.GetProperty("reason").GetString() == "too_long", label);
            }
        }

        TestContext.Current.TestOutputHelper?.WriteLine(
            "AC6b: build_label 128 composed/decomposed accepted (stored NFC), 129 composed/decomposed refused too_long");
        (await world.CountRunsAsync()).ShouldBe(2, "only the two in-range requests wrote a run");
    }

    /// <summary>AC7: the three roles holding manual_run:write create; viewer reads but cannot create; a member with no role reads nothing.</summary>
    [Fact]
    public async Task Create_PermissionMatrix_WriteRolesCreate_ViewerReads_NoRoleRefused()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var approved = await world.CreateCaseAsync(world.Item, "Pay with a saved card");
        var body = new { name = "Permission run", build_label = "v1", selection = new { case_ids = new[] { approved } } };

        var created = await world.CreateRunAsync(body);
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var runId = created.Id("run_id");

        var lines = new List<string>();
        foreach (var role in new[] { "qa_engineer", "test_maintainer", "tenant_admin" })
        {
            var user = await world.AddMemberAsync(role);
            var answer = await world.CreateRunAsync(body, user);
            answer.Status.ShouldBe(HttpStatusCode.Created, $"{role} holds manual_run:write: {answer.ErrorMessage}");
            lines.Add($"{role}=201");
        }

        var viewer = await world.AddMemberAsync("viewer");
        (await world.CreateRunAsync(body, viewer)).Status.ShouldBe(HttpStatusCode.Forbidden, "viewer holds no manual_run:write");
        (await world.ListRunsAsync(user: viewer)).Status.ShouldBe(HttpStatusCode.OK, "viewer holds authoring:read");
        var detail = await world.GetRunAsync(runId, user: viewer);
        detail.Status.ShouldBe(HttpStatusCode.OK, detail.ErrorMessage);
        detail.Body.GetProperty("cases").GetArrayLength().ShouldBe(1);
        lines.Add("viewer=create:403,list:200,detail:200");

        var noRole = await world.AddMemberAsync(null);
        (await world.CreateRunAsync(body, noRole)).Status.ShouldBe(HttpStatusCode.Forbidden, "no role, no write");
        (await world.ListRunsAsync(user: noRole)).Status.ShouldBe(HttpStatusCode.Forbidden, "no role, no read");
        (await world.GetRunAsync(runId, user: noRole)).Status.ShouldBe(HttpStatusCode.Forbidden, "no role, no detail");
        lines.Add("member_without_role=create:403,list:403,detail:403");

        TestContext.Current.TestOutputHelper?.WriteLine("AC7: " + string.Join("; ", lines));
    }

    private static object Selection(string member, object value) => member switch
    {
        "feature_node_id" => new { name = "Refusal", build_label = "v1", selection = new { feature_node_id = value } },
        "requirement_ids" => new { name = "Refusal", build_label = "v1", selection = new { requirement_ids = value } },
        _ => new { name = "Refusal", build_label = "v1", selection = new { case_ids = value } },
    };

    private static object WithEnvironment(Guid caseId, Guid revisionId) => new
    {
        name = "Refusal",
        build_label = "v1",
        selection = new { case_ids = new[] { caseId } },
        environment_revision_id = revisionId,
    };

    private static object WithRelease(Guid caseId, Guid releaseId) => new
    {
        name = "Refusal",
        build_label = "v1",
        selection = new { case_ids = new[] { caseId } },
        release_id = releaseId,
    };

    private static async Task LinkRequirementAsync(ManualRunWorld world, Guid? item = null, Guid? caseId = null)
    {
        var column = item is not null ? "checklist_item_id" : "manual_test_case_id";
        var target = item ?? caseId!.Value;
        await world.ExecuteAsync($"""
            insert into public.requirement_link (id, org_id, project_id, requirement_id, requirement_version_id, {column})
            select gen_random_uuid(), r.org_id, r.project_id, r.id, v.id, '{target:D}'
              from public.requirement r
              join public.requirement_version v
                on v.org_id = r.org_id and v.project_id = r.project_id and v.requirement_id = r.id
               and v.version_no = r.head_version_no
             where r.id = '{world.Requirement:D}';
            """);
    }

    private static Guid IdOf(JsonElement element, string name) => element.GetProperty(name).GetGuid();

    private sealed record CreatedRun(Guid RunId, JsonElement[] Cases, int Retired, int NotApproved);

    private static CreatedRun Created(ApiAnswer answer)
    {
        answer.Status.ShouldBe(HttpStatusCode.Created, answer.ErrorMessage);
        var excluded = answer.Body.GetProperty("excluded");

        return new CreatedRun(
            answer.Id("run_id"),
            answer.Body.GetProperty("cases").EnumerateArray().ToArray(),
            excluded.GetProperty("retired").GetInt32(),
            excluded.GetProperty("not_approved").GetInt32());
    }
}
