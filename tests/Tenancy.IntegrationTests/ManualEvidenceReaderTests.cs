using Evidgate.Modules.Authoring.Contracts;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The manual-evidence reader over the real tenant transaction: ordered bound revisions, limit overflow, unreadable
/// versions and absent status, the selector union, priority floor, unresolved ids, newest version pin, retired
/// exclusion, tenant/project isolation and the constant statement count of both reads.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class ManualEvidenceReaderTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public ManualEvidenceReaderTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) =>
        (_fixture, _hosts) = (fixture, hosts);

    [Fact]
    public async Task ReadBound_OrdersByClosedAtThenRevisionId_AndOverflowReturnsEmpty()
    {
        await using var world = await StartAsync();
        var resultCase = Guid.CreateVersion7();
        var resultVersion = Guid.CreateVersion7();
        var results = ResultsJson(new
        {
            manual_test_case_id = resultCase,
            authoring_version_id = resultVersion,
            status = "passed",
        });
        var baseTime = BaseTime;
        var oldest = Guid.Parse("0190a000-0000-7000-8000-000000000003");
        var tieLow = Guid.Parse("0190a000-0000-7000-8000-000000000001");
        var tieHigh = Guid.Parse("0190a000-0000-7000-8000-000000000002");
        await SeedRevisionAsync(world, world.ActiveRelease, Hash('c'), baseTime.AddMinutes(-5), results, revisionId: oldest);
        await SeedRevisionAsync(world, world.ActiveRelease, Hash('c'), baseTime, results, revisionId: tieLow);
        await SeedRevisionAsync(world, world.ActiveRelease, Hash('c'), baseTime, results, revisionId: tieHigh);

        var ordered = await ReadAsync(world, world.Project, world.ActiveRelease, 10);

        ordered.Exceeded.ShouldBeFalse();
        ordered.Revisions.Select(r => r.RevisionId).ShouldBe([oldest, tieLow, tieHigh]);
        ordered.Revisions[0].ClosedAt.ShouldBe(baseTime.AddMinutes(-5));
        ordered.Revisions[0].ReleaseComponentsHash.ShouldBe(Hash('c'));
        ordered.Revisions[0].ContentHash.ShouldStartWith("sha256:");
        ordered.Revisions[0].ManualRunId.ShouldNotBe(Guid.Empty);
        ordered.Revisions[0].Results.ShouldBe([new ManualCaseResult(resultCase, resultVersion, "passed")]);

        var overflow = await ReadAsync(world, world.Project, world.ActiveRelease, 2);
        overflow.Exceeded.ShouldBeTrue();
        overflow.Revisions.ShouldBeEmpty();

        var exact = await ReadAsync(world, world.Project, world.ActiveRelease, 3);
        exact.Exceeded.ShouldBeFalse();
        exact.Revisions.Count.ShouldBe(3);
    }

    [Fact]
    public async Task ReadBound_UnreadableRevisionHasNoResults_AndAbsentOrNullStatusReadsNull()
    {
        await using var world = await StartAsync();
        var firstCase = Guid.CreateVersion7();
        var firstVersion = Guid.CreateVersion7();
        var secondCase = Guid.CreateVersion7();
        var secondVersion = Guid.CreateVersion7();
        var readableResults = ResultsJson(
            new { manual_test_case_id = firstCase, authoring_version_id = firstVersion },
            new
            {
                manual_test_case_id = secondCase,
                authoring_version_id = secondVersion,
                status = (string?)null,
                files = (string[])["evidence.png"],
                executed_at = "2026-12-24T10:00:00Z",
                result_id = Guid.CreateVersion7(),
            });
        await SeedRevisionAsync(
            world, world.ActiveRelease, Hash('c'), At(0), readableResults, canonicalVersion: 2);
        await SeedRevisionAsync(
            world,
            world.ActiveRelease,
            Hash('c'),
            At(1),
            ResultsJson(new { manual_test_case_id = firstCase, authoring_version_id = firstVersion, status = "failed" }),
            canonicalVersion: 99);

        var read = await ReadAsync(world, world.Project, world.ActiveRelease, 10);

        read.Exceeded.ShouldBeFalse();
        read.Revisions.Count.ShouldBe(2);
        var readable = read.Revisions[0];
        readable.Readable.ShouldBeTrue();
        readable.Results.ShouldBe(
        [
            new ManualCaseResult(firstCase, firstVersion, null),
            new ManualCaseResult(secondCase, secondVersion, null),
        ]);
        var unreadable = read.Revisions[1];
        unreadable.Readable.ShouldBeFalse();
        unreadable.Results.ShouldBeEmpty();
    }

    [Fact]
    public async Task Resolve_UnionsSubtreesAndRequirementLinks_OrderedByCaseId()
    {
        await using var world = await StartAsync();
        var grandNode = await SeedNodeAsync(world, world.ChildNode, "Grand", 0);
        var grandItem = await SeedItemAsync(world, grandNode, "Grand item", 0);
        var directItem = await SeedItemAsync(world, world.Node, "Direct item", 2);
        var unrelatedItem = await SeedItemAsync(world, world.Node, "Unrelated item", 3);
        var subCase = await SeedCaseAsync(world, world.Item, "SUB-001", priority: "medium");
        var grandCase = await SeedCaseAsync(world, grandItem, "GRD-001", priority: "low");
        var directCase = await SeedCaseAsync(world, directItem, "DIR-001");
        var indirectCase = await SeedCaseAsync(world, world.OtherItem, "IND-001");
        var unrelatedCase = await SeedCaseAsync(world, unrelatedItem, "UNR-001", priority: "critical");
        var requirement = await SeedRequirementAsync(world, "Pay by saved card");
        await LinkRequirementAsync(world, requirement, itemId: world.OtherItem);
        await LinkRequirementAsync(world, requirement, caseId: directCase.Id);

        var resolved = await ResolveAsync(
            world,
            new ManualCaseSelector([world.ChildNode], [requirement.RequirementId], null));

        resolved.SelectorResolved.ShouldBeTrue();
        resolved.Exceeded.ShouldBeFalse();
        var expectedIds = Ordered(subCase.Id, grandCase.Id, directCase.Id, indirectCase.Id);
        var versions = new Dictionary<Guid, Guid?>
        {
            [subCase.Id] = subCase.Versions[1],
            [grandCase.Id] = grandCase.Versions[1],
            [directCase.Id] = directCase.Versions[1],
            [indirectCase.Id] = indirectCase.Versions[1],
        };
        resolved.Cases.ShouldBe(expectedIds.Select(id => new ManualRequiredCase(id, versions[id])).ToArray());
        resolved.Cases.Any(c => c.CaseId == unrelatedCase.Id).ShouldBeFalse();
    }

    [Fact]
    public async Task Resolve_MinPriorityAlone_SelectsProjectCasesAtOrAbove_WithDraftsAndWithoutRetired()
    {
        await using var world = await StartAsync();
        var critical = await SeedCaseAsync(world, world.Item, "CRI-001", priority: "critical");
        var highDraft = await SeedCaseAsync(world, world.Item, "DRF-001", priority: "high", state: "draft");
        var highApproved = await SeedCaseAsync(world, world.Item, "HIG-001", priority: "high");
        await SeedCaseAsync(world, world.Item, "MED-001", priority: "medium");
        await SeedCaseAsync(world, world.Item, "LOW-001", priority: "low");
        await SeedCaseAsync(world, world.Item, "RET-001", priority: "high", state: "retired");

        var resolved = await ResolveAsync(world, new ManualCaseSelector([], [], "high"));

        resolved.SelectorResolved.ShouldBeTrue();
        resolved.Exceeded.ShouldBeFalse();
        resolved.Cases.Select(c => c.CaseId).ShouldBe(Ordered(critical.Id, highDraft.Id, highApproved.Id));
    }

    [Fact]
    public async Task Resolve_UnresolvedSelectorId_IsReported_AndContributesNothing()
    {
        await using var world = await StartAsync();
        var ownCase = await SeedCaseAsync(world, world.Item, "OWN-001");

        var mixed = await ResolveAsync(
            world,
            new ManualCaseSelector([world.ChildNode, world.SiblingNode], [], null));
        mixed.SelectorResolved.ShouldBeFalse();
        mixed.Exceeded.ShouldBeFalse();
        mixed.Cases.ShouldBe([new ManualRequiredCase(ownCase.Id, ownCase.Versions[1])]);

        var foreign = await ResolveAsync(
            world,
            new ManualCaseSelector([], [world.ForeignRequirement], null));
        foreign.SelectorResolved.ShouldBeFalse();
        foreign.Exceeded.ShouldBeFalse();
        foreign.Cases.ShouldBeEmpty();

        var sibling = await ResolveAsync(world, new ManualCaseSelector([world.SiblingNode], [], null));
        sibling.SelectorResolved.ShouldBeFalse();
        sibling.Cases.ShouldBeEmpty();
    }

    [Fact]
    public async Task ReadBound_SiblingProjectAndForeignOrg_ReadNothing()
    {
        await using var world = await StartAsync();
        var results = ResultsJson(new
        {
            manual_test_case_id = Guid.CreateVersion7(),
            authoring_version_id = Guid.CreateVersion7(),
            status = "passed",
        });
        var own = await SeedRevisionAsync(world, world.ActiveRelease, Hash('a'), At(0), results);
        var sibling = await SeedRevisionAsync(
            world, world.SiblingRelease, Hash('b'), At(0), results, projectId: world.SiblingProject);
        var foreign = await SeedRevisionAsync(
            world,
            world.ForeignRelease,
            Hash('d'),
            At(0),
            results,
            orgId: world.ForeignOrg,
            projectId: world.ForeignProject);

        var ownRead = await ReadAsync(world, world.Project, world.ActiveRelease, 10);
        ownRead.Revisions.Select(r => r.RevisionId).ShouldBe([own]);

        var siblingAsOwn = await ReadAsync(world, world.Project, world.SiblingRelease, 10);
        siblingAsOwn.Revisions.ShouldBeEmpty();

        var foreignAsOwn = await ReadAsync(world, world.Project, world.ForeignRelease, 10);
        foreignAsOwn.Revisions.ShouldBeEmpty();

        var foreignProjectAsOwnOrg = await ReadAsync(world, world.ForeignProject, world.ForeignRelease, 10);
        foreignProjectAsOwnOrg.Revisions.ShouldBeEmpty();

        var siblingRead = await ReadAsync(world, world.SiblingProject, world.SiblingRelease, 10);
        siblingRead.Revisions.Select(r => r.RevisionId).ShouldBe([sibling]);
        (await world.ScalarAsync<long>(
            $"select count(*) from public.manual_evidence_revision where id = '{foreign:D}'")).ShouldBe(1);
    }

    [Fact]
    public async Task Resolve_PinsNewestVersion_AndUnversionedCaseHasNullVersion()
    {
        await using var world = await StartAsync();
        var versioned = await SeedCaseAsync(world, world.Item, "VER-001", versions: [1, 3, 2]);
        var unversioned = await SeedCaseAsync(world, world.Item, "NOV-001", versions: []);

        var resolved = await ResolveAsync(world, new ManualCaseSelector([world.ChildNode], [], null));

        resolved.SelectorResolved.ShouldBeTrue();
        resolved.Exceeded.ShouldBeFalse();
        var expectedIds = Ordered(versioned.Id, unversioned.Id);
        var versions = new Dictionary<Guid, Guid?>
        {
            [versioned.Id] = versioned.Versions[3],
            [unversioned.Id] = null,
        };
        resolved.Cases.ShouldBe(expectedIds.Select(id => new ManualRequiredCase(id, versions[id])).ToArray());
    }

    [Fact]
    public async Task Resolve_RetiredCase_IsExcluded_WhileDraftIsIncluded()
    {
        await using var world = await StartAsync();
        var draft = await SeedCaseAsync(world, world.Item, "DRA-001", state: "draft");
        await SeedCaseAsync(world, world.Item, "RET-001", state: "retired");
        var approved = await SeedCaseAsync(world, world.Item, "APP-001", state: "approved");

        var resolved = await ResolveAsync(world, new ManualCaseSelector([world.ChildNode], [], null));

        resolved.SelectorResolved.ShouldBeTrue();
        resolved.Cases.Select(c => c.CaseId).ShouldBe(Ordered(draft.Id, approved.Id));
    }

    [Fact]
    public async Task Resolve_StatementCount_IsIndependentOfCaseCount()
    {
        await using var world = await StartAsync();
        await world.SeedBulkCasesAsync(world.Item, "FEW", 3);
        var few = await CountResolveAsync(world, new ManualCaseSelector([world.ChildNode], [], null));
        await world.SeedBulkCasesAsync(world.Item, "MANY", 40);
        var many = await CountResolveAsync(world, new ManualCaseSelector([world.ChildNode], [], null));

        few.Cases.ShouldBe(3);
        many.Cases.ShouldBe(43);
        few.Statements.ShouldBeGreaterThan(0);
        few.Statements.ShouldBeLessThanOrEqualTo(2);
        many.Statements.ShouldBe(few.Statements);
        TestContext.Current.SendDiagnosticMessage(
            $"resolve statements: 3 cases = {few.Statements}, 43 cases = {many.Statements}");
    }

    [Fact]
    public async Task ReadBound_StatementCount_IsIndependentOfRevisionCount()
    {
        await using var world = await StartAsync();
        var results = ResultsJson(new
        {
            manual_test_case_id = Guid.CreateVersion7(),
            authoring_version_id = Guid.CreateVersion7(),
            status = "passed",
        });
        await SeedRevisionAsync(world, world.ActiveRelease, Hash('c'), At(0), results);
        var few = await CountReadAsync(world, world.Project, world.ActiveRelease, 200);
        for (var minute = 1; minute <= 8; minute++)
        {
            await SeedRevisionAsync(world, world.ActiveRelease, Hash('c'), At(minute), results);
        }

        var many = await CountReadAsync(world, world.Project, world.ActiveRelease, 200);

        few.Revisions.ShouldBe(1);
        many.Revisions.ShouldBe(9);
        few.Statements.ShouldBeGreaterThan(0);
        few.Statements.ShouldBeLessThanOrEqualTo(2);
        many.Statements.ShouldBe(few.Statements);
        TestContext.Current.SendDiagnosticMessage(
            $"read statements: 1 revision = {few.Statements}, 9 revisions = {many.Statements}");
    }
}
