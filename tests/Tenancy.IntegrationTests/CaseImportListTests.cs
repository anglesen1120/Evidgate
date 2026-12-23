using System.Net;
using System.Text.Json;
using Evidgate.Modules.Catalog.Infrastructure.Persistence;
using Npgsql;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The pending list: keyset paging over (created_at, id) stays duplicate-free and skip-free while rows arrive between
/// pages, and the list query is planned through <c>case_import_pending_idx</c>.
/// </summary>
[Trait("Category", "Docker")]
public sealed class CaseImportListTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture = fixture;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task List_PagesByKeyset_WithRowsInsertedBetweenPages_NoDuplicateNoSkip()
    {
        await using var world = await CaseImportWorld.StartAsync(_fixture, hosts);
        await SeedPendingAtAsync(world, 1000, 1100, 1200, 1300, 1400, 1500, 1600);

        var seen = new List<Guid>();
        var first = await world.ListAsync(query: "limit=2");
        CaseImportWorld.ShouldBeStatus(first, HttpStatusCode.OK);
        seen.AddRange(Ids(first));
        var cursor = first.Body.GetProperty("next_cursor").GetString();
        cursor.ShouldNotBeNull();
        seen.Count.ShouldBe(2);

        await SeedPendingAtAsync(world, 1150, 1250);
        var second = await world.ListAsync(query: $"limit=2&cursor={Uri.EscapeDataString(cursor)}");
        seen.AddRange(Ids(second));
        var secondCursor = second.Body.GetProperty("next_cursor").GetString();
        secondCursor.ShouldNotBeNull();
        secondCursor.ShouldNotBe(cursor);

        await SeedPendingAtAsync(world, 1350);
        cursor = secondCursor;
        while (cursor is not null)
        {
            var page = await world.ListAsync(query: $"limit=2&cursor={Uri.EscapeDataString(cursor)}");
            CaseImportWorld.ShouldBeStatus(page, HttpStatusCode.OK);
            seen.AddRange(Ids(page));
            cursor = page.Body.GetProperty("next_cursor").ValueKind == JsonValueKind.Null
                ? null
                : page.Body.GetProperty("next_cursor").GetString();
        }

        var expected = (await world.RowsAsync()).Select(row => row.Id).ToList();
        expected.Count.ShouldBe(10);
        seen.Count.ShouldBe(expected.Count);
        seen.Distinct().Count().ShouldBe(seen.Count);
        seen.ShouldBe(expected);
    }

    [Fact]
    public async Task List_RowsSharingOneCreatedAt_PageById_AcrossASameInstantInsert()
    {
        await using var world = await CaseImportWorld.StartAsync(_fixture, hosts);
        await SeedPendingAtAsync(world, 1000, 1000, 1000, 1000, 1000);
        var seen = new List<Guid>();
        string? cursor = null;

        do
        {
            var page = await world.ListAsync(query: cursor is null ? "limit=2" : $"limit=2&cursor={Uri.EscapeDataString(cursor)}");
            CaseImportWorld.ShouldBeStatus(page, HttpStatusCode.OK);
            seen.AddRange(Ids(page));
            if (cursor is null)
            {
                await SeedPendingAtAsync(world, 1000);
            }

            cursor = page.Body.GetProperty("next_cursor").GetString();
        }
        while (cursor is not null);

        seen.ShouldBe((await world.RowsAsync()).Select(row => row.Id));
        seen.Count.ShouldBe(6);
    }

    [Fact]
    public async Task List_RefusesBadStateAndBadCursor_AndFiltersByState()
    {
        await using var world = await CaseImportWorld.StartAsync(_fixture, hosts);
        await SeedPendingAtAsync(world, 1000, 1100, 1200);

        var badState = await world.ListAsync(query: "state=pending");

        CaseImportWorld.ShouldBeStatus(badState, HttpStatusCode.UnprocessableEntity);
        var badCursor = await world.ListAsync(query: "cursor=garbage");

        CaseImportWorld.ShouldBeStatus(badCursor, HttpStatusCode.UnprocessableEntity);
        var conflicted = await world.ListAsync(query: "state=conflicted");

        CaseImportWorld.ShouldBeStatus(conflicted, HttpStatusCode.OK);
        conflicted.Body.GetProperty("items").GetArrayLength().ShouldBe(0);
        var unmapped = await world.ListAsync();

        CaseImportWorld.ShouldBeStatus(unmapped, HttpStatusCode.OK);
        unmapped.Body.GetProperty("items").GetArrayLength().ShouldBe(3);
    }

    [Fact]
    public async Task List_Explain_UsesCaseImportPendingIndex()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var api = TenancyApiFactory.RealResolver(_fixture.AppConnectionString(database.Name));
        var user = Guid.CreateVersion7();
        Guid org;
        Guid project;
        using (var setup = api.CreateClient())
        {
            org = await CreateOrgAsync(setup, user, Unique.Slug("plan"));
            project = await CreateProjectAsync(setup, user, org, Unique.Slug("list"));
        }

        await _fixture.ExecuteAsync(
            database.Name,
            $"""
            insert into public.case_import_identity
              (id, org_id, project_id, producer_id, suite_key, name_hash, display_name, created_at)
            select gen_random_uuid(), '{org:D}', '{project:D}', 'pytest-junitxml', 'suite',
                   'sha256:' || lpad(to_hex(g), 64, '0'), 'name-' || g,
                   timestamptz '2026-01-01T00:00:00Z' + g * interval '1 second'
              from generate_series(1, 3000) g;
            analyze public.case_import_identity;
            """);

        await using var connection = new NpgsqlConnection(_fixture.AppConnectionString(database.Name));
        await connection.OpenAsync(Token);
        await using var transaction = await connection.BeginTransactionAsync(Token);
        await using (var set = new NpgsqlCommand("select set_config('evidgate.org_id', @org, true)", connection, transaction))
        {
            set.Parameters.AddWithValue("org", org.ToString());
            await set.ExecuteScalarAsync(Token);
        }

        var cursorTime = DateTimeOffset.Parse("2026-01-01T00:20:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var firstPlan = await ExplainAsync(connection, transaction, CaseImportSql.FirstPage, org, project, cursorTime, null);
        AssertPendingIndex(firstPlan);
        var nextPlan = await ExplainAsync(connection, transaction, CaseImportSql.NextPage, org, project, cursorTime, Guid.CreateVersion7());
        AssertPendingIndex(nextPlan);
    }

    private static void AssertPendingIndex(string plan)
    {
        var (nodeTypes, indexNames) = ListRunsIndexPlanTests.PlanNodes(plan);

        indexNames.ShouldContain("case_import_pending_idx", "expected case_import_pending_idx in " + plan);
        nodeTypes.ShouldNotContain("Sort", "expected no Sort in " + plan);
        nodeTypes.ShouldNotContain("Seq Scan", "expected no Seq Scan in " + plan);
    }

    private static async Task<string> ExplainAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string sql,
        Guid org,
        Guid project,
        DateTimeOffset cursorTime,
        Guid? cursorId)
    {
        await using var command = new NpgsqlCommand("explain (format json) " + sql, connection, transaction);
        command.Parameters.AddWithValue("org_id", org);
        command.Parameters.AddWithValue("project_id", project);
        command.Parameters.AddWithValue("state", "unmapped");
        command.Parameters.AddWithValue("limit", 51);
        if (cursorId is { } id)
        {
            command.Parameters.AddWithValue("cursor_created_at", cursorTime);
            command.Parameters.AddWithValue("cursor_id", id);
        }

        return (string)(await command.ExecuteScalarAsync(Token))!;
    }

    private static IEnumerable<Guid> Ids(ApiAnswer page) =>
        page.Body.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid());

    /// <summary>Inserts pending rows at fixed milliseconds past 2026-01-01, so order and interleaving are deterministic.</summary>
    private async Task SeedPendingAtAsync(CaseImportWorld world, params int[] milliseconds)
    {
        var values = string.Join(
            ",\n",
            milliseconds.Select((ms, index) =>
                $"('{Guid.CreateVersion7():D}', '{world.Org:D}', '{world.Project:D}', 'pytest-junitxml', 'suite', "
                + $"'sha256:{Guid.NewGuid():N}{Guid.NewGuid():N}', "
                + $"'name-{ms}-{index}', timestamptz '2026-01-01T00:00:00Z' + interval '{ms} milliseconds')"));
        await _fixture.ExecuteAsync(
            world.Database,
            "insert into public.case_import_identity "
            + "(id, org_id, project_id, producer_id, suite_key, name_hash, display_name, created_at) values " + values);
    }
}
