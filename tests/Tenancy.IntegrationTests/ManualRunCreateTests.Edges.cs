using System.Net;
using System.Text.Json;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The create-run edge rules: exclusion counts, an empty selection, the 500-case cap, the selection shape, the name
/// boundary and the Idempotency-Key contract. Every refusal is asserted to leave no <c>manual_run</c> row.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class ManualRunCreateTests
{
    /// <summary>Draft and retired cases are counted per reason; a selection with no approved case is refused with no row.</summary>
    private static readonly string[] NotAUuid = ["not-a-uuid"];

    [Fact]
    public async Task Create_ExcludedCases_AreCountedRetiredAndNotApproved()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var approved = await world.CreateCaseAsync(world.Item, "Approved case");
        var draft = await world.CreateCaseAsync(world.Item, "Draft case", "draft");
        var retired = await world.CreateCaseAsync(world.Item, "Retired case", "retired");

        var byNode = Created(await world.CreateRunAsync(new
        {
            name = "By node",
            build_label = "v1",
            selection = new { feature_node_id = world.ChildNode },
        }));
        byNode.Cases.Length.ShouldBe(1);
        IdOf(byNode.Cases[0], "manual_test_case_id").ShouldBe(approved);
        byNode.Retired.ShouldBe(1);
        byNode.NotApproved.ShouldBe(1);

        var mixed = Created(await world.CreateRunAsync(new
        {
            name = "Mixed",
            build_label = "v1",
            selection = new { case_ids = new[] { draft, approved, retired } },
        }));
        mixed.Cases.Length.ShouldBe(1);
        IdOf(mixed.Cases[0], "manual_test_case_id").ShouldBe(approved);
        mixed.Retired.ShouldBe(1);
        mixed.NotApproved.ShouldBe(1);

        var refused = await world.CreateRunAsync(new
        {
            name = "Excluded only",
            build_label = "v1",
            selection = new { case_ids = new[] { draft, retired } },
        });
        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        refused.ErrorCode.ShouldBe("request_invalid");
        refused.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
            detail.GetProperty("path").GetString() == "/selection"
            && detail.GetProperty("reason").GetString() == "no_approved_case");
        (await world.CountRunsAsync()).ShouldBe(2, "the refusal writes no run");

        TestContext.Current.TestOutputHelper?.WriteLine(
            $"exclusions: node run pinned=1 retired={byNode.Retired} not_approved={byNode.NotApproved}; " +
            $"mixed run pinned=1 retired={mixed.Retired} not_approved={mixed.NotApproved}; excluded-only=422 no_approved_case");
    }

    /// <summary>An empty array, a requirement without links or a node without cases is a 422 and writes no run.</summary>
    [Fact]
    public async Task Create_EmptySelection_Is422AndLeavesNoRun()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var emptyCases = await world.CreateRunAsync(new { name = "Empty cases", build_label = "v1", selection = new { case_ids = Array.Empty<Guid>() } });
        emptyCases.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        emptyCases.ErrorCode.ShouldBe("request_invalid");
        emptyCases.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
            detail.GetProperty("path").GetString() == "/selection/case_ids"
            && detail.GetProperty("reason").GetString() == "out_of_range");

        var emptyRequirements = await world.CreateRunAsync(new { name = "Empty reqs", build_label = "v1", selection = new { requirement_ids = Array.Empty<Guid>() } });
        emptyRequirements.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        emptyRequirements.ErrorCode.ShouldBe("request_invalid");
        emptyRequirements.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
            detail.GetProperty("path").GetString() == "/selection/requirement_ids"
            && detail.GetProperty("reason").GetString() == "out_of_range");

        var noLinks = await world.CreateRunAsync(new { name = "No links", build_label = "v1", selection = new { requirement_ids = new[] { world.Requirement } } });
        noLinks.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        noLinks.ErrorCode.ShouldBe("request_invalid");
        noLinks.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
            detail.GetProperty("path").GetString() == "/selection"
            && detail.GetProperty("reason").GetString() == "no_approved_case");

        var noCases = await world.CreateRunAsync(new { name = "No cases", build_label = "v1", selection = new { feature_node_id = world.ChildNode } });
        noCases.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        noCases.ErrorCode.ShouldBe("request_invalid");
        noCases.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
            detail.GetProperty("path").GetString() == "/selection"
            && detail.GetProperty("reason").GetString() == "no_approved_case");

        (await world.CountRunsAsync()).ShouldBe(0);
        TestContext.Current.TestOutputHelper?.WriteLine(
            "empty selection: empty case_ids/requirement_ids=422 out_of_range; unlinked requirement=422 no_approved_case; case-less node=422 no_approved_case; runs=0");
    }

    /// <summary>More than 500 approved cases is a 422 whose message carries the count; exactly 500 pins all 500.</summary>
    [Fact]
    public async Task Create_OverCap_Is422WithTheCount_And500PinsAll()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var ids = await world.SeedBulkCasesAsync(world.Item, "BULK", 501);

        var over = await world.CreateRunAsync(new
        {
            name = "Over cap",
            build_label = "v1",
            selection = new { feature_node_id = world.ChildNode },
        });
        over.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        over.ErrorCode.ShouldBe("request_invalid");
        over.ErrorMessage.ShouldNotBeNull();
        over.ErrorMessage.ShouldContain("501");
        over.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
            detail.GetProperty("path").GetString() == "/selection"
            && detail.GetProperty("reason").GetString() == "too_many_cases");
        (await world.CountRunsAsync()).ShouldBe(0, "the over-cap refusal writes no run");

        var atCap = Created(await world.CreateRunAsync(new
        {
            name = "At cap",
            build_label = "v1",
            selection = new { case_ids = ids[..500] },
        }));
        atCap.Cases.Length.ShouldBe(500);
        atCap.Cases[^1].GetProperty("position").GetInt32().ShouldBe(500);
        atCap.Cases.Select(c => IdOf(c, "manual_test_case_id")).Distinct().Count().ShouldBe(500);
        (await world.CountRunsAsync()).ShouldBe(1);

        TestContext.Current.TestOutputHelper?.WriteLine(
            $"over cap: 501 approved -> 422 too_many_cases ('{over.ErrorMessage}'); 500 named cases -> 201 pinned={atCap.Cases.Length} positions 1..500");
    }

    /// <summary>The selection names exactly one of the three members; unknown members and bad uuids get their own 422 path.</summary>
    [Fact]
    public async Task Create_SelectionShape_ZeroOrTwoMembersAndUnknownMembers_Are422()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var approved = await world.CreateCaseAsync(world.Item, "Approved case");
        var body = new { name = "Shape", build_label = "v1", selection = new { case_ids = new[] { approved } } };

        (await world.CreateRunAsync(new { name = "Absent selection", build_label = "v1" })).ErrorCode.ShouldBe("request_invalid");
        var absent = await world.CreateRunAsync(new { name = "Absent selection", build_label = "v1" });
        DetailHas(absent, "/selection", "required");

        var empty = await world.CreateRunAsync(new { name = "Empty selection", build_label = "v1", selection = new { } });
        DetailHas(empty, "/selection", "one_required");

        var two = await world.CreateRunAsync(new
        {
            name = "Two members",
            build_label = "v1",
            selection = new { feature_node_id = world.Node, case_ids = new[] { approved } },
        });
        DetailHas(two, "/selection", "one_required");

        var twoLists = await world.CreateRunAsync(new
        {
            name = "Two lists",
            build_label = "v1",
            selection = new { requirement_ids = new[] { world.Requirement }, case_ids = new[] { approved } },
        });
        DetailHas(twoLists, "/selection", "one_required");

        var three = await world.CreateRunAsync(new
        {
            name = "Three members",
            build_label = "v1",
            selection = new { feature_node_id = world.Node, requirement_ids = new[] { world.Requirement }, case_ids = new[] { approved } },
        });
        DetailHas(three, "/selection", "one_required");

        var unknownSelection = await world.CreateRunAsync(new
        {
            name = "Unknown selection member",
            build_label = "v1",
            selection = new { case_ids = new[] { approved }, extra = true },
        });
        DetailHas(unknownSelection, "/selection/extra", "unknown_field");

        var unknownRoot = await world.CreateRunAsync(new
        {
            name = "Unknown root member",
            build_label = "v1",
            selection = new { case_ids = new[] { approved } },
            artifact_reference = "s3://bucket/object",
        });
        DetailHas(unknownRoot, "/artifact_reference", "unknown_field");

        var badUuid = await world.CreateRunAsync(new
        {
            name = "Bad uuid",
            build_label = "v1",
            selection = new { case_ids = NotAUuid },
        });
        DetailHas(badUuid, "/selection/case_ids", "invalid_value");

        var badEnvironment = await world.CreateRunAsync(new
        {
            name = "Bad env",
            build_label = "v1",
            selection = new { case_ids = new[] { approved } },
            environment_revision_id = "not-a-uuid",
        });
        DetailHas(badEnvironment, "/environment_revision_id", "invalid_value");

        // The shape itself is valid: the same body answers 201, so every refusal above is the shape and not the request.
        (await world.CreateRunAsync(body)).Status.ShouldBe(HttpStatusCode.Created);
        (await world.CountRunsAsync()).ShouldBe(1);
        TestContext.Current.TestOutputHelper?.WriteLine(
            "selection shape: absent/required, {}=one_required, two/three=one_required, /selection/extra=unknown_field, /artifact_reference=unknown_field, bad uuids=invalid_value; valid body=201, runs=1");
    }

    /// <summary>The name is 1..200 code points after NFC and trim; 200 accepted, 201 refused, padded names stored trimmed, unstorable text refused.</summary>
    [Fact]
    public async Task Create_NameBoundaries_TrimmedNfcAndStorableText()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var approved = await world.CreateCaseAsync(world.Item, "Approved case");
        var selection = new { case_ids = new[] { approved } };

        var max = new string('n', 200);
        var accepted = await world.CreateRunAsync(new { name = max, build_label = "v1", selection });
        accepted.Status.ShouldBe(HttpStatusCode.Created, accepted.ErrorMessage);
        (await world.GetRunAsync(accepted.Id("run_id"))).Text("name").ShouldBe(max);

        var trimmed = await world.CreateRunAsync(new { name = "  Nightly on main  ", build_label = "v1", selection });
        trimmed.Status.ShouldBe(HttpStatusCode.Created, trimmed.ErrorMessage);
        var trimmedRead = await world.GetRunAsync(trimmed.Id("run_id"));
        trimmedRead.Text("name").ShouldBe("Nightly on main");

        var over = await world.CreateRunAsync(new { name = new string('n', 201), build_label = "v1", selection });
        DetailHas(over, "/name", "too_long");

        var blank = await world.CreateRunAsync(new { name = "   ", build_label = "v1", selection });
        DetailHas(blank, "/name", "required");

        var control = await world.CreateRunAsync(new { name = "Nightly\tbuild", build_label = "v1", selection });
        DetailHas(control, "/name", "invalid_text");

        var rawNul = JsonSerializer.Serialize(new { name = "Nightly", build_label = "v1", selection })
            .Replace("\"Nightly\"", "\"Night\\u0000ly\"", StringComparison.Ordinal);
        var nul = await world.CreateRunRawAsync(rawNul);
        DetailHas(nul, "/name", "invalid_text");

        var rawSurrogate = JsonSerializer.Serialize(new { name = "Nightly", build_label = "v1", selection })
            .Replace("\"Nightly\"", "\"Night\\ud800ly\"", StringComparison.Ordinal);
        var surrogate = await world.CreateRunRawAsync(rawSurrogate);
        DetailHas(surrogate, "/name", "invalid_text");

        (await world.CountRunsAsync()).ShouldBe(2);
        TestContext.Current.TestOutputHelper?.WriteLine(
            "name boundaries: 200 accepted, trimmed stored 'Nightly on main', 201 too_long, blank required, tab invalid_text, NUL invalid_text, lone surrogate invalid_text; runs=2");
    }

    /// <summary>The create is idempotent per key: a replay returns the stored answer, a different body conflicts, a missing key is 400.</summary>
    [Fact]
    public async Task Create_IdempotencyKey_ReplaysRefusesConflictAndRequiresTheHeader()
    {
        await using var world = await ManualRunWorld.StartAsync(_fixture, _hosts);
        var approved = await world.CreateCaseAsync(world.Item, "Approved case");
        var key = NewKey();
        var body = new { name = "Idempotent", build_label = "v1", selection = new { case_ids = new[] { approved } } };

        var noKey = await world.Client.SendAsync(HttpMethod.Post, world.RunsPath, world.As(world.Admin), body);
        noKey.Status.ShouldBe(HttpStatusCode.BadRequest, noKey.ErrorMessage);
        noKey.ErrorCode.ShouldBe("request_invalid");
        noKey.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
            detail.GetProperty("path").GetString() == "/Idempotency-Key" && detail.GetProperty("reason").GetString() == "required");
        (await world.CountRunsAsync()).ShouldBe(0, "no key, no run");

        var first = await world.CreateRunAsync(body, key: key);
        first.Status.ShouldBe(HttpStatusCode.Created, first.ErrorMessage);
        var runId = first.Id("run_id");

        var replay = await world.CreateRunAsync(body, key: key);
        replay.Status.ShouldBe(HttpStatusCode.Created, replay.ErrorMessage);
        replay.Id("run_id").ShouldBe(runId);
        replay.Body.GetRawText().ShouldBe(first.Body.GetRawText());
        (await world.CountRunsAsync()).ShouldBe(1, "a replay writes no second run");

        var conflict = await world.CreateRunAsync(
            new { name = "Different name", build_label = "v1", selection = new { case_ids = new[] { approved } } }, key: key);
        conflict.Status.ShouldBe(HttpStatusCode.Conflict);
        conflict.ErrorCode.ShouldBe("idempotency_conflict");
        (await world.CountRunsAsync()).ShouldBe(1, "a conflict writes no run");

        var other = await world.CreateRunAsync(body, key: NewKey());
        other.Status.ShouldBe(HttpStatusCode.Created, other.ErrorMessage);
        other.Id("run_id").ShouldNotBe(runId);
        (await world.CountRunsAsync()).ShouldBe(2, "a fresh key creates another run");

        TestContext.Current.TestOutputHelper?.WriteLine(
            $"idempotency: missing key=400 required, replay=201 same run {runId:D}, different body=409 idempotency_conflict, fresh key=201 new run; runs=2");
    }

    private static void DetailHas(ApiAnswer answer, string path, string reason)
    {
        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("request_invalid");
        answer.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
            detail.GetProperty("path").GetString() == path && detail.GetProperty("reason").GetString() == reason);
    }
}
