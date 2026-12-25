using System.Globalization;
using System.Text.Json;
using Evidgate.Modules.Catalog.Contracts;
using Evidgate.Modules.Catalog.Infrastructure.Persistence;
using Npgsql;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// <see cref="ICatalogContracts.GetSuiteCoverageAsync"/> over a real PostgreSQL and the real host, on a caller-owned
/// tenant transaction. Each test states the predicate whose removal makes it fail.
/// </summary>
[Trait("Category", "Docker")]
public sealed class CatalogSuiteCoverageTests(PostgresTenancyFixture fixture, ITestOutputHelper output)
{
    private const int LargeMemberCount = 10_000;

    private sealed record World(
        TenancyApiFactory Api,
        HttpClient Client,
        string Database,
        Guid User,
        Guid Org,
        Guid Project) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Api.DisposeAsync();
        }
    }

    private sealed record SeededMember(Guid CaseRevisionId, string VariantHash, bool Required);

    private sealed record SeededSuite(Guid SuiteRevisionId, IReadOnlyList<SeededMember> Members);

    private async Task<World> StartAsync()
    {
        var database = await fixture.SharedDatabaseAsync();
        var api = TenancyApiFactory.RealResolver(fixture.AppConnectionString(database));
        var client = api.CreateClient();
        var user = Guid.CreateVersion7();
        var org = await CreateOrgAsync(client, user, Unique.Slug("acme"));
        var project = await CreateProjectAsync(client, user, org, Unique.Slug("checkout"));

        return new World(api, client, database, user, org, project);
    }

    /// <summary>A second tenant through the real routes, for the isolation cases.</summary>
    private static async Task<(Guid Org, Guid Project)> CreateOtherTenantAsync(World world, string slug)
    {
        var user = Guid.CreateVersion7();
        var org = await CreateOrgAsync(world.Client, user, Unique.Slug(slug));
        var project = await CreateProjectAsync(world.Client, user, org, Unique.Slug(slug + "-project"));

        return (org, project);
    }

    /// <summary>One set-based insert for every member, its case, revision and variant, in a single statement.</summary>
    private const string SeedSuiteMembersSql = """
        with input as (
          select m.ordinality, m.case_id, m.case_revision_id, m.variant_id, m.variant_hash, m.required
            from rows from (
                   jsonb_to_recordset(@members::jsonb)
                     as (case_id uuid, case_revision_id uuid, variant_id uuid, variant_hash text, required boolean)
                 ) with ordinality
              as m(case_id, case_revision_id, variant_id, variant_hash, required, ordinality)
        ),
        cases as (
          insert into public.test_case (id, org_id, project_id, annotation_id, name, framework, first_seen_commit)
          select i.case_id, @org_id, @project_id, gen_random_uuid(), 'case-' || (i.ordinality - 1), 'playwright', 'abcdef0'
            from input i
          returning id
        ),
        revisions as (
          insert into public.test_revision
            (id, org_id, case_id, revision_hash, commit_sha, file_path, framework, content_sha256, assertion_hash)
          select i.case_revision_id, @org_id, i.case_id,
                 'sha256:' || md5(i.case_revision_id::text) || md5(i.case_revision_id::text || 'r'),
                 'abcdef0', 'tests/case-' || (i.ordinality - 1) || '.spec.ts', 'playwright',
                 'sha256:' || md5(i.case_revision_id::text) || md5(i.case_revision_id::text || 'c'),
                 'sha256:' || md5(i.case_revision_id::text) || md5(i.case_revision_id::text || 'a')
            from input i
          returning id
        ),
        variants as (
          insert into public.variant (id, org_id, project_id, variant_hash, params)
          select i.variant_id, @org_id, @project_id, i.variant_hash, '{}'
            from input i
          returning id
        ),
        member_rows as (
          insert into public.suite_member
            (id, org_id, suite_revision_id, case_revision_id, variant_id, ordinal, required)
          select gen_random_uuid(), @org_id, @suite_revision_id, i.case_revision_id, i.variant_id,
                 (i.ordinality - 1)::int, i.required
            from input i
          returning id
        )
        select count(*)::int from member_rows
        """;

    /// <summary>
    /// One committed suite revision of <paramref name="memberCount"/> members, written as the migration role in one
    /// transaction because the suite insert guard seals a revision when the transaction that created it ends.
    /// </summary>
    private async Task<SeededSuite> SeedSuiteAsync(
        World world,
        Guid org,
        Guid project,
        int memberCount,
        HashSet<int>? optionalIndices = null)
    {
        var suiteId = Guid.CreateVersion7();
        var suiteRevisionId = Guid.CreateVersion7();
        var (members, payload) = BuildSeedMembers(suiteRevisionId, memberCount, optionalIndices);

        await using var scope = await TenantScope.BeginAsync(fixture.OwnerConnectionString(world.Database));
        (await scope.ExecuteAsync(
            "insert into public.suite (id, org_id, project_id, name, slug) "
            + "values (@id, @org_id, @project_id, 'coverage', @slug)",
            ("id", suiteId),
            ("org_id", org),
            ("project_id", project),
            ("slug", "coverage-" + suiteId.ToString("N")[..16]))).ShouldBe(1);
        (await scope.ExecuteAsync(
            """
            insert into public.suite_revision
              (id, org_id, suite_id, revision_no, revision_hash, shard_strategy, retry_policy)
            values (@id, @org_id, @suite_id, 1, @hash, '{"kind":"none"}', '{"max_retries":0}')
            """,
            ("id", suiteRevisionId),
            ("org_id", org),
            ("suite_id", suiteId),
            ("hash", "sha256:" + suiteRevisionId.ToString("N") + suiteRevisionId.ToString("N")))).ShouldBe(1);

        // One set-based insert so the 10,000-member seed costs one statement, like the read it prepares for.
        var inserted = await scope.ScalarAsync<int>(
            SeedSuiteMembersSql,
            ("org_id", org),
            ("project_id", project),
            ("suite_revision_id", suiteRevisionId),
            ("members", payload));
        inserted.ShouldBe(memberCount);
        await scope.CommitAsync();

        return new SeededSuite(suiteRevisionId, members);
    }

    /// <summary>The members to seed with their variant hashes and the JSON rows the seed statement reads.</summary>
    private static (IReadOnlyList<SeededMember> Members, string Payload) BuildSeedMembers(
        Guid suiteRevisionId,
        int memberCount,
        HashSet<int>? optionalIndices)
    {
        // The random tail: a UUIDv7 starts with its timestamp, which two seeds of one test share.
        var slot = suiteRevisionId.ToString("N")[^8..];
        var members = new List<SeededMember>(memberCount);
        var rows = new List<object>(memberCount);

        for (var index = 0; index < memberCount; index++)
        {
            var required = optionalIndices is null || !optionalIndices.Contains(index);
            var variantHash = "sha256:" + slot + index.ToString("x56", CultureInfo.InvariantCulture);
            members.Add(new SeededMember(Guid.CreateVersion7(), variantHash, required));
            rows.Add(new
            {
                case_id = Guid.CreateVersion7(),
                case_revision_id = members[^1].CaseRevisionId,
                variant_id = Guid.CreateVersion7(),
                variant_hash = variantHash,
                required,
            });
        }

        return (members, JsonSerializer.Serialize(rows));
    }

    private static PlannedCaseVariant[] PairsOf(SeededSuite suite) =>
        [.. suite.Members.Select(member => new PlannedCaseVariant(member.CaseRevisionId, member.VariantHash))];

    private static string LargerVariantHash(string suffix) => "sha256:" + new string('f', 64 - suffix.Length) + suffix;

    // ------------------------------------------------------------------ counts

    [Fact]
    public async Task GetSuiteCoverageAsync_FullPlanCoversEveryRequiredMember()
    {
        await using var world = await StartAsync();
        var suite = await SeedSuiteAsync(world, world.Org, world.Project, 3);

        await using var caller = await ContractScope.BeginAsync(world.Api, world.Org);
        var counts = await caller.Resolve<ICatalogContracts>().GetSuiteCoverageAsync(
            world.Org, suite.SuiteRevisionId, PairsOf(suite), TestContext.Current.CancellationToken);

        counts.RequiredMembers.ShouldBe(3);
        counts.CoveredMembers.ShouldBe(3);
    }

    [Fact]
    public async Task GetSuiteCoverageAsync_PartialPlanCountsOnlyPlannedMembers()
    {
        await using var world = await StartAsync();
        var suite = await SeedSuiteAsync(world, world.Org, world.Project, 3);
        var pairs = PairsOf(suite)[..2];

        await using var caller = await ContractScope.BeginAsync(world.Api, world.Org);
        var counts = await caller.Resolve<ICatalogContracts>().GetSuiteCoverageAsync(
            world.Org, suite.SuiteRevisionId, pairs, TestContext.Current.CancellationToken);

        // The mutation this pins: counting the plan's pairs instead of the members they cover would answer 2 required.
        counts.RequiredMembers.ShouldBe(3);
        counts.CoveredMembers.ShouldBe(2);
    }

    [Fact]
    public async Task GetSuiteCoverageAsync_MissingVariantOfCoveredCaseIsNotCovered()
    {
        await using var world = await StartAsync();
        var suite = await SeedSuiteAsync(world, world.Org, world.Project, 1);
        var member = suite.Members[0];

        await using var caller = await ContractScope.BeginAsync(world.Api, world.Org);
        var contracts = caller.Resolve<ICatalogContracts>();

        var otherVariant = await contracts.GetSuiteCoverageAsync(
            world.Org,
            suite.SuiteRevisionId,
            [new PlannedCaseVariant(member.CaseRevisionId, LargerVariantHash("1"))],
            TestContext.Current.CancellationToken);
        otherVariant.RequiredMembers.ShouldBe(1);
        otherVariant.CoveredMembers.ShouldBe(0, "the same case revision under another variant hash runs another member");

        var sameVariant = await contracts.GetSuiteCoverageAsync(
            world.Org,
            suite.SuiteRevisionId,
            [new PlannedCaseVariant(member.CaseRevisionId, member.VariantHash)],
            TestContext.Current.CancellationToken);
        sameVariant.CoveredMembers.ShouldBe(1);
    }

    [Fact]
    public async Task GetSuiteCoverageAsync_IgnoresOptionalMembersAndExtraPlannedCases()
    {
        await using var world = await StartAsync();
        var suite = await SeedSuiteAsync(world, world.Org, world.Project, 3, new HashSet<int> { 1 });
        var pairs = PairsOf(suite);
        var optional = pairs[1];
        var allWithExtra = pairs
            .Append(new PlannedCaseVariant(Guid.CreateVersion7(), LargerVariantHash("2")))
            .ToArray();

        await using var caller = await ContractScope.BeginAsync(world.Api, world.Org);
        var contracts = caller.Resolve<ICatalogContracts>();

        var full = await contracts.GetSuiteCoverageAsync(
            world.Org, suite.SuiteRevisionId, allWithExtra, TestContext.Current.CancellationToken);
        full.RequiredMembers.ShouldBe(2, "the optional member is not required");
        full.CoveredMembers.ShouldBe(2, "only the two required members are covered, extra pairs have no effect");

        var optionalOnly = await contracts.GetSuiteCoverageAsync(
            world.Org,
            suite.SuiteRevisionId,
            [optional, new PlannedCaseVariant(Guid.CreateVersion7(), LargerVariantHash("3"))],
            TestContext.Current.CancellationToken);
        optionalOnly.RequiredMembers.ShouldBe(2);
        optionalOnly.CoveredMembers.ShouldBe(0, "covering an optional member and unknown pairs covers no required member");
    }

    [Fact]
    public async Task GetSuiteCoverageAsync_SamePairOnTwoTargetEnvironmentsCountsOnce()
    {
        await using var world = await StartAsync();
        var suite = await SeedSuiteAsync(world, world.Org, world.Project, 2);
        var first = new PlannedCaseVariant(suite.Members[0].CaseRevisionId, suite.Members[0].VariantHash);
        var second = new PlannedCaseVariant(suite.Members[1].CaseRevisionId, suite.Members[1].VariantHash);

        await using var caller = await ContractScope.BeginAsync(world.Api, world.Org);
        var counts = await caller.Resolve<ICatalogContracts>().GetSuiteCoverageAsync(
            world.Org, suite.SuiteRevisionId, [first, first, second, second], TestContext.Current.CancellationToken);

        // A pair planned for staging and production is two planned executions but one covered member.
        counts.RequiredMembers.ShouldBe(2);
        counts.CoveredMembers.ShouldBe(2);
    }

    // ------------------------------------------------------------------ tenant isolation

    [Fact]
    public async Task GetSuiteCoverageAsync_CountsNothingForAnotherTenantsRevisionOrPairs()
    {
        await using var world = await StartAsync();
        var (otherOrg, otherProject) = await CreateOtherTenantAsync(world, "rival");
        var mine = await SeedSuiteAsync(world, world.Org, world.Project, 2);
        var theirs = await SeedSuiteAsync(world, otherOrg, otherProject, 3, new HashSet<int> { 0 });
        var myPairs = PairsOf(mine);
        var theirPairs = PairsOf(theirs);

        await using var caller = await ContractScope.BeginAsync(world.Api, world.Org);
        var contracts = caller.Resolve<ICatalogContracts>();

        // Positive control: the scope's own revision and pairs answer their counts.
        var own = await contracts.GetSuiteCoverageAsync(
            world.Org, mine.SuiteRevisionId, myPairs, TestContext.Current.CancellationToken);
        own.ShouldBe(new SuiteCoverageCounts(2, 2));

        // Dropping the suite_revision_id predicate would count the scope's own members for a foreign revision id.
        var foreignRevision = await contracts.GetSuiteCoverageAsync(
            world.Org, theirs.SuiteRevisionId, myPairs, TestContext.Current.CancellationToken);
        foreignRevision.ShouldBe(new SuiteCoverageCounts(0, 0));

        // Dropping the trusted org_id predicate (relying on row level security alone) lets the caller name a foreign org.
        var foreignOrg = await contracts.GetSuiteCoverageAsync(
            otherOrg, theirs.SuiteRevisionId, theirPairs, TestContext.Current.CancellationToken);
        foreignOrg.ShouldBe(new SuiteCoverageCounts(0, 0));

        // Own revision and org_id, pairs naming the other tenant's case revision and variant hash cover nothing.
        var foreignPairs = await contracts.GetSuiteCoverageAsync(
            world.Org, mine.SuiteRevisionId, theirPairs, TestContext.Current.CancellationToken);
        foreignPairs.ShouldBe(new SuiteCoverageCounts(2, 0));

        // A foreign variant hash beside the scope's own case revision is not the member's pair either.
        var mixedPair = new PlannedCaseVariant(mine.Members[0].CaseRevisionId, theirs.Members[1].VariantHash);
        var mixed = await contracts.GetSuiteCoverageAsync(
            world.Org, mine.SuiteRevisionId, [mixedPair, myPairs[1]], TestContext.Current.CancellationToken);
        mixed.ShouldBe(new SuiteCoverageCounts(2, 1));
    }

    // ------------------------------------------------------------------ cost and plan

    [Fact]
    public async Task GetSuiteCoverageAsync_SendsOneStatementForOneAndTenThousandMembers()
    {
        await using var world = await StartAsync();
        var small = await SeedSuiteAsync(world, world.Org, world.Project, 1);
        var large = await SeedSuiteAsync(world, world.Org, world.Project, LargeMemberCount);

        await using var caller = await ContractScope.BeginAsync(world.Api, world.Org);
        var contracts = caller.Resolve<ICatalogContracts>();

        world.Api.Statements.Clear();
        var smallCounts = await contracts.GetSuiteCoverageAsync(
            world.Org, small.SuiteRevisionId, PairsOf(small), TestContext.Current.CancellationToken);
        var smallStatements = world.Api.Statements.Snapshot().Count;

        world.Api.Statements.Clear();
        var largeCounts = await contracts.GetSuiteCoverageAsync(
            world.Org, large.SuiteRevisionId, PairsOf(large), TestContext.Current.CancellationToken);
        var largeStatements = world.Api.Statements.Snapshot().Count;

        smallCounts.ShouldBe(new SuiteCoverageCounts(1, 1));
        largeCounts.ShouldBe(new SuiteCoverageCounts(LargeMemberCount, LargeMemberCount));
        output.WriteLine($"coverage read statements: 1 member = {smallStatements}, 10,000 members = {largeStatements}");
        smallStatements.ShouldBe(1, "the coverage counts are one statement whatever the member or plan count");
        largeStatements.ShouldBe(smallStatements);
    }

    [Fact]
    public async Task GetSuiteCoverageAsync_TenThousandMembers_PlanHasNoNestedLoopOverThePairs()
    {
        await using var world = await StartAsync();
        var suite = await SeedSuiteAsync(world, world.Org, world.Project, LargeMemberCount);
        var planned = JsonSerializer.Serialize(PairsOf(suite).Select(pair => new
        {
            case_revision_id = pair.CaseRevisionId,
            variant_hash = pair.VariantHash,
        }));

        var lines = await ExplainCoverageAsync(world.Database, world.Org, suite.SuiteRevisionId, planned);
        var text = string.Join(Environment.NewLine, lines);
        output.WriteLine("EXPLAIN (ANALYZE, BUFFERS) of the coverage read over 10,000 members:");
        output.WriteLine(text);

        text.ShouldContain(
            "jsonb_to_recordset",
            customMessage: "the plan must show the pairs as the set-valued input it was given");
        text.ShouldContain("Buffers", customMessage: "EXPLAIN ran with BUFFERS");
        AssertNoNestedLoopOverPairs(lines);
    }

    private async Task<IReadOnlyList<string>> ExplainCoverageAsync(
        string database,
        Guid org,
        Guid suiteRevisionId,
        string plannedJson)
    {
        var lines = new List<string>();
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = new NpgsqlConnection(fixture.AppConnectionString(database));
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await using (var tenant = new NpgsqlCommand(
            "select set_config('evidgate.org_id', @org_id, true)", connection, transaction))
        {
            tenant.Parameters.AddWithValue("org_id", org.ToString("D", CultureInfo.InvariantCulture));
            await tenant.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        }

        await using var command = new NpgsqlCommand(
            "explain (analyze, buffers) " + EvaluationReadSql.LoadSuiteCoverage, connection, transaction);
        command.Parameters.AddWithValue("org_id", org);
        command.Parameters.AddWithValue("suite_revision_id", suiteRevisionId);
        command.Parameters.AddWithValue("planned", plannedJson);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            lines.Add(reader.GetString(0));
        }

        lines.ShouldNotBeEmpty();
        return lines;
    }

    /// <summary>
    /// A nested loop whose subtree reads the pairs would run the JSON function once per member or probe per pair; the
    /// set operation must consume <c>jsonb_to_recordset</c> once, outside any nested loop.
    /// </summary>
    private static void AssertNoNestedLoopOverPairs(IReadOnlyList<string> lines)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            if (!lines[i].Contains("Nested Loop", StringComparison.Ordinal))
            {
                continue;
            }

            var nodeIndent = IndentOf(lines[i]);
            for (var j = i + 1; j < lines.Count; j++)
            {
                if (lines[j].Trim().Length == 0)
                {
                    continue;
                }

                if (IndentOf(lines[j]) <= nodeIndent)
                {
                    break;
                }

                lines[j].ShouldNotContain(
                    "jsonb_to_recordset",
                    customMessage: $"the pairs must not be read inside '{lines[i].Trim()}'");
            }
        }
    }

    private static int IndentOf(string line)
    {
        var indent = 0;
        while (indent < line.Length && line[indent] == ' ')
        {
            indent++;
        }

        return indent;
    }
}
