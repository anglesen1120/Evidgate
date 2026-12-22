using System.Net;
using System.Net.Http.Headers;
using Npgsql;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Merge and split through the batched apply: the executed
/// moves, deletes and lineage rows, the versions they write, and the batch reason composed into them.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class AuthoringMergeSplitTests
{
    private static readonly CancellationToken Token = TestContext.Current.CancellationToken;
    private static int _caseCode;

    private readonly PostgresTenancyFixture _fixture;

    public AuthoringMergeSplitTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    /// <summary>Three sources merge into one survivor; every case moves, each source is retired, survivor untouched.</summary>
    [Fact]
    public async Task Merge_ThreeSourcesIntoOne_MovesCasesAndWritesLineage()
    {
        await using var world = await StartAsync();
        var survivor = await CreateItemAsync(world, "Survivor");
        var sources = new[]
        {
            await CreateItemAsync(world, "Source A"),
            await CreateItemAsync(world, "Source B"),
            await CreateItemAsync(world, "Source C"),
        };
        var survivorCase = await InsertCaseAsync(world, survivor);
        var movedCases = new[] { await InsertCaseAsync(world, sources[0]), await InsertCaseAsync(world, sources[1]), await InsertCaseAsync(world, sources[2]) };
        var change = await QueueMergeAsync(world, survivor, sources);

        var applied = await ApplyAsync(world, await SelectionEtagAsync(world, change), reason: null, change);

        applied.Status.ShouldBe(HttpStatusCode.OK, applied.ErrorMessage);
        var batch = applied.Id("batch_id");
        applied.Body.GetProperty("applied_change_ids").EnumerateArray().Select(e => e.GetGuid()).ShouldBe([change]);

        // Survivor and its case took no version at all; it is named on no lineage row.
        (await TextAsync(world, "select state from public.authoring_change where id = @id", ("id", change))).ShouldBe("applied");
        (await IntAsync(world, "select version from public.checklist_item where id = @id", ("id", survivor))).ShouldBe(1);
        (await IntAsync(world, "select version from public.manual_test_case where id = @id", ("id", survivorCase))).ShouldBe(1);
        (await VersionsAsync(world, survivor)).Count.ShouldBe(1);
        (await RowsAsync(world, "select version_no, change_kind, reason, batch_id from public.authoring_version where entity_id = @id", r => new VersionRow(r.GetInt32(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetGuid(3)), ("id", survivorCase))).Count.ShouldBe(0);

        // Each source is soft-deleted at version 2 with its reason and this batch, and its case moved to the survivor.
        for (var index = 0; index < sources.Length; index++)
        {
            var source = sources[index];
            (await IntAsync(world, "select version from public.checklist_item where id = @id", ("id", source))).ShouldBe(2);
            (await IntAsync(world, "select count(*)::int from public.checklist_item where id = @id and deleted_at is not null", ("id", source))).ShouldBe(1);
            var itemVersions = await VersionsAsync(world, source);
            itemVersions.Count.ShouldBe(2);
            itemVersions[1].ShouldBe(new VersionRow(2, "delete", $"merged into {survivor:D}", batch));

            var moved = movedCases[index];
            (await TextAsync(world, "select checklist_item_id::text from public.manual_test_case where id = @id", ("id", moved))).ShouldBe(survivor.ToString("D"));
            (await IntAsync(world, "select version from public.manual_test_case where id = @id", ("id", moved))).ShouldBe(2);
            (await IntAsync(world, "select count(*)::int from public.manual_test_case where id = @id and state = 'draft' and deleted_at is null", ("id", moved))).ShouldBe(1);
            var caseVersions = await VersionsAsync(world, moved);
            caseVersions.ShouldBe([new VersionRow(2, "update", $"merged from {source:D}", batch)]);
        }

        // One merged_into row per source, written under this change and batch, and returned in the answer.
        var lineage = await LineageAsync(world);
        lineage.Count.ShouldBe(3);
        for (var index = 0; index < sources.Length; index++)
        {
            var source = sources[index];
            lineage.Single(row => row.FromItemId == source).ShouldBe(new LineageRow(source, survivor, "merged_into", change, batch));
        }
        var returned = ResponseLineage(applied);
        returned.Count.ShouldBe(3);
        returned.ShouldBe([.. sources.Select(source => (source, survivor, "merged_into"))], ignoreOrder: true);
        ResponseVersions(applied).ShouldNotContain(entry => entry.EntityId == survivor);
        ResponseVersions(applied).Count.ShouldBe(6);
        (await CountAsync(world, "select count(*) from public.authoring_change where id = @id and state = 'applied' and applied_batch_id = @batch", ("id", change), ("batch", batch))).ShouldBe(1);
    }

    /// <summary>One item splits into three; cases route by assignment or default, the original is retired.</summary>
    [Fact]
    public async Task Split_OneIntoThree_CreatesItemsRoutesCasesAndWritesLineage()
    {
        await using var world = await StartAsync();
        var original = await CreateItemAsync(world, "Original");
        var defaultCase = await InsertCaseAsync(world, original);
        var assignedCase = await InsertCaseAsync(world, original);
        var split = await QueueSplitAsync(world, original,
            new object[] { new { title = "Split A" }, new { title = "Split B" }, new { title = "Split C", priority = "low" } },
            new[] { new { case_id = assignedCase, item_index = 1 } });

        var applied = await ApplyAsync(world, await SelectionEtagAsync(world, split), reason: null, split);

        applied.Status.ShouldBe(HttpStatusCode.OK, applied.ErrorMessage);
        var batch = applied.Id("batch_id");
        var lineage = ResponseLineage(applied);
        lineage.Count.ShouldBe(3);
        lineage.ShouldAllBe(row => row.From == original && row.Relation == "split_from");
        var first = lineage[0].To;
        var second = lineage[1].To;
        var third = lineage[2].To;
        new[] { first, second, third }.Distinct().Count().ShouldBe(3);

        // Original is soft-deleted at version 2 and claims no live case any more.
        (await CountAsync(world, "select count(*) from public.checklist_item where id = @id and deleted_at is not null and version = 2", ("id", original))).ShouldBe(1);
        var originalVersions = await VersionsAsync(world, original);
        originalVersions.Count.ShouldBe(2);
        originalVersions[1].ShouldBe(new VersionRow(2, "delete", $"split into {first:D} (+2 more)", batch));
        (await CountAsync(world, "select count(*) from public.manual_test_case where checklist_item_id = @id and deleted_at is null", ("id", original))).ShouldBe(0);

        // Three new live items on the same node: version 1, active, manual, medium default (low kept where given), one create version each.
        var newItems = await RowsAsync(world,
            "select id, title, priority, state, source, feature_node_id from public.checklist_item where id = any(@ids) order by title",
            r => (Id: r.GetGuid(0), Title: r.GetString(1), Priority: r.GetString(2), State: r.GetString(3), Source: r.GetString(4), Node: r.GetGuid(5)),
            ("ids", new[] { first, second, third }));
        newItems.Count.ShouldBe(3);
        newItems.Select(item => (item.Title, item.Priority, item.State, item.Source, item.Node)).ShouldBe(
        [
            ("Split A", "medium", "active", "manual", world.Category),
            ("Split B", "medium", "active", "manual", world.Category),
            ("Split C", "low", "active", "manual", world.Category),
        ]);
        foreach (var item in newItems)
        {
            (await IntAsync(world, "select version from public.checklist_item where id = @id", ("id", item.Id))).ShouldBe(1);
            (await VersionsAsync(world, item.Id)).ShouldBe([new VersionRow(1, "create", null, batch)]);
        }

        // The default case goes to the first new item, the assigned one to its named index; both bump to version 2.
        (await TextAsync(world, "select checklist_item_id::text from public.manual_test_case where id = @id", ("id", defaultCase))).ShouldBe(first.ToString("D"));
        (await TextAsync(world, "select checklist_item_id::text from public.manual_test_case where id = @id", ("id", assignedCase))).ShouldBe(second.ToString("D"));
        foreach (var moved in new[] { defaultCase, assignedCase })
        {
            (await IntAsync(world, "select version from public.manual_test_case where id = @id", ("id", moved))).ShouldBe(2);
            (await VersionsAsync(world, moved)).ShouldBe([new VersionRow(2, "update", null, batch)]);
        }

        // Response carries the three creates, two moves and one delete; lineage rows are on the DB too.
        ResponseVersions(applied).Count.ShouldBe(6);
        (await LineageAsync(world)).ShouldBe(
            [.. new[] { first, second, third }.Select(to => new LineageRow(original, to, "split_from", split, batch))],
            ignoreOrder: true);
        (await CountAsync(world, "select count(*) from public.authoring_change where id = @id and state = 'applied' and applied_batch_id = @batch", ("id", split), ("batch", batch))).ShouldBe(1);
    }

    /// <summary>The batch reason is composed after every row's own reason, stored on the versions, never in audit metadata.</summary>
    [Fact]
    public async Task Apply_BatchReason_IsComposedIntoEveryVersionAndKeptOutOfAudit()
    {
        await using var world = await StartAsync();
        var deleted = await CreateItemAsync(world, "To delete");
        var original = await CreateItemAsync(world, "To split");
        var moved = await InsertCaseAsync(world, original);
        const string Queued = "queued why";
        const string Batch = "batch why";
        var delete = await QueueAsync(world, deleted, "delete", new { }, Queued);
        delete.Status.ShouldBe(HttpStatusCode.Created, delete.ErrorMessage);
        var split = await QueueSplitAsync(world, original,
            new[] { new { title = "Part A" }, new { title = "Part B" }, new { title = "Part C" } }, null);
        var deleteId = delete.Id("change_id");

        var applied = await ApplyAsync(world, await SelectionEtagAsync(world, deleteId, split), Batch, deleteId, split);

        applied.Status.ShouldBe(HttpStatusCode.OK, applied.ErrorMessage);
        var first = ResponseLineage(applied)[0].To;
        (await VersionsAsync(world, deleted)).Single(row => row.ChangeKind == "delete").Reason.ShouldBe($"{Queued} — {Batch}");
        var originalDelete = (await VersionsAsync(world, original)).Single(row => row.ChangeKind == "delete");
        originalDelete.Reason.ShouldBe($"split into {first:D} (+2 more) — {Batch}");
        (await VersionsAsync(world, moved)).Single().Reason.ShouldBe(Batch);
        foreach (var to in ResponseLineage(applied).Select(row => row.To))
        {
            (await VersionsAsync(world, to)).Single().Reason.ShouldBe(Batch);
        }
        (await CountAsync(world, "select count(*) from public.audit_log where org_id = @org and action = 'authoring.change.apply' and coalesce(metadata::text, '') like '%' || @batch || '%'", ("org", world.Org), ("batch", Batch))).ShouldBe(0);
        (await CountAsync(world, "select count(*) from public.audit_log where org_id = @org and coalesce(metadata::text, '') like '%' || @queued || '%'", ("org", world.Org), ("queued", Queued))).ShouldBe(0);
    }

    /// <summary>Editing a merge source after queueing changes the selection's ETag read from the route.</summary>
    [Fact]
    public async Task SelectionEtag_CoversMergeSources()
    {
        await using var world = await StartAsync();
        var survivor = await CreateItemAsync(world, "Survivor");
        var source = await CreateItemAsync(world, "Source");
        var change = await QueueMergeAsync(world, survivor, [source]);
        var before = await SelectionEtagAsync(world, change);

        var edited = await world.Client.SendAsync(
            HttpMethod.Patch,
            $"{world.Items}/{source:D}",
            world.Admin,
            new { title = "Source edited" },
            NewKey(),
            "\"1\"");
        edited.Status.ShouldBe(HttpStatusCode.OK, edited.ErrorMessage);

        (await SelectionEtagAsync(world, change)).ShouldNotBe(before, "a merge source belongs to the selection the batch ETag covers");
    }

    private static async Task<Guid> CreateItemAsync(World world, string title)
    {
        var created = await world.Client.SendAsync(HttpMethod.Post, world.Items, world.Admin, new { node_id = world.Category, title, priority = "high" }, NewKey());
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        return created.Id("item_id");
    }

    private static async Task<Guid> InsertCaseAsync(World world, Guid item)
    {
        var id = Guid.CreateVersion7();
        await ExecuteAsync(world,
            """
            insert into public.manual_test_case (id, org_id, project_id, checklist_item_id, code, title, steps, priority, state, source)
            values (@id, @org, @project, @item, @code, 'Seeded case',
                    jsonb_build_object('steps', jsonb_build_array(jsonb_build_object('no', 1, 'action', 'Open', 'expected', 'Shown'))),
                    'high', 'draft', 'manual')
            """,
            ("id", id), ("org", world.Org), ("project", world.Project), ("item", item),
            ("code", string.Create(System.Globalization.CultureInfo.InvariantCulture, $"APY-{Interlocked.Increment(ref _caseCode):D3}")));
        return id;
    }

    private static Task<ApiAnswer> QueueAsync(World world, Guid targetId, string type, object payload, string? reason = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["target_kind"] = "checklist_item",
            ["target_id"] = targetId,
            ["change_type"] = type,
            ["payload"] = payload,
        };
        if (reason is not null)
        {
            body["reason"] = reason;
        }
        return world.Client.SendAsync(HttpMethod.Post, world.Changes, world.Admin, body, NewKey());
    }

    private static async Task<Guid> QueueMergeAsync(World world, Guid survivor, Guid[] sources)
    {
        var queued = await QueueAsync(world, survivor, "merge",
            new { survivor_item_id = survivor, source_item_ids = sources.Prepend(survivor).ToArray() });
        queued.Status.ShouldBe(HttpStatusCode.Created, queued.ErrorMessage);
        return queued.Id("change_id");
    }

    private static async Task<Guid> QueueSplitAsync(World world, Guid item, object[] newItems, object[]? assignments)
    {
        var payload = assignments is null
            ? (object)new { new_items = newItems }
            : new { new_items = newItems, case_assignments = assignments };
        var queued = await QueueAsync(world, item, "split", payload);
        queued.Status.ShouldBe(HttpStatusCode.Created, queued.ErrorMessage);
        return queued.Id("change_id");
    }

    private static async Task<string> SelectionEtagAsync(World world, params Guid[] changeIds)
    {
        var ids = string.Join(",", changeIds.Select(id => id.ToString("D")));
        var answer = await world.Client.SendAsync(HttpMethod.Get, $"{world.Changes}?ids={ids}", world.Admin);
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        return answer.ETag ?? throw new InvalidOperationException("the selection read returned no ETag");
    }

    private static Task<ApiAnswer> ApplyAsync(World world, string etag, string? reason, params Guid[] changeIds)
    {
        var body = new Dictionary<string, object?> { ["change_ids"] = changeIds };
        if (reason is not null)
        {
            body["reason"] = reason;
        }
        return world.Client.SendAsync(HttpMethod.Post, $"{world.Changes}:apply", world.Admin, body, NewKey(), etag);
    }

    private static IReadOnlyList<(Guid From, Guid To, string Relation)> ResponseLineage(ApiAnswer answer) =>
    [
        .. answer.Body.GetProperty("lineage").EnumerateArray().Select(row =>
            (row.GetProperty("from_item_id").GetGuid(), row.GetProperty("to_item_id").GetGuid(), row.GetProperty("relation").GetString()!)),
    ];

    private static IReadOnlyList<(string Kind, Guid EntityId, int VersionNo)> ResponseVersions(ApiAnswer answer) =>
    [
        .. answer.Body.GetProperty("versions").EnumerateArray().Select(row =>
            (row.GetProperty("entity_kind").GetString()!, row.GetProperty("entity_id").GetGuid(), row.GetProperty("version_no").GetInt32())),
    ];

    private static Task<IReadOnlyList<VersionRow>> VersionsAsync(World world, Guid entityId) =>
        RowsAsync(world,
            "select version_no, change_kind, reason, batch_id from public.authoring_version where entity_id = @id order by version_no",
            r => new VersionRow(r.GetInt32(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetGuid(3)),
            ("id", entityId));

    private static Task<IReadOnlyList<LineageRow>> LineageAsync(World world) =>
        RowsAsync(world,
            "select from_item_id, to_item_id, relation, change_id, batch_id from public.checklist_item_lineage where org_id = @org and project_id = @project order by from_item_id, to_item_id",
            r => new LineageRow(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetGuid(3), r.GetGuid(4)),
            ("org", world.Org), ("project", world.Project));

    private static Task<string?> TextAsync(World world, string sql, params (string Name, object Value)[] parameters) =>
        WithOwnerAsync(world, sql, async command => await command.ExecuteScalarAsync(Token) as string, parameters);

    private static Task<int> IntAsync(World world, string sql, params (string Name, object Value)[] parameters) =>
        WithOwnerAsync(world, sql, async command => Convert.ToInt32(await command.ExecuteScalarAsync(Token), System.Globalization.CultureInfo.InvariantCulture), parameters);

    private static Task<long> CountAsync(World world, string sql, params (string Name, object Value)[] parameters) =>
        WithOwnerAsync(world, sql, async command => Convert.ToInt64(await command.ExecuteScalarAsync(Token), System.Globalization.CultureInfo.InvariantCulture), parameters);

    private static async Task ExecuteAsync(World world, string sql, params (string Name, object Value)[] parameters) =>
        await WithOwnerAsync(world, sql, async command => await command.ExecuteNonQueryAsync(Token), parameters);

    private static Task<IReadOnlyList<T>> RowsAsync<T>(World world, string sql, Func<NpgsqlDataReader, T> map, params (string Name, object Value)[] parameters) =>
        WithOwnerAsync(world, sql, async command =>
        {
            var rows = new List<T>();
            await using var reader = await command.ExecuteReaderAsync(Token);
            while (await reader.ReadAsync(Token))
            {
                rows.Add(map(reader));
            }
            return (IReadOnlyList<T>)rows;
        }, parameters);

    private static async Task<T> WithOwnerAsync<T>(World world, string sql, Func<NpgsqlCommand, Task<T>> run, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(world.OwnerConnectionString);
        await connection.OpenAsync(Token);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }
        return await run(command);
    }

    private async Task<World> StartAsync()
    {
        var database = await _fixture.SharedDatabaseAsync();
        var api = TenancyApiFactory.RealResolver(_fixture.AppConnectionString(database));
        var client = api.CreateClient();
        var user = Guid.CreateVersion7();
        var org = await CreateOrgAsync(client, user, Unique.Slug("acme"));
        var project = await CreateProjectAsync(client, user, org, Unique.Slug("checkout"));
        var world = new World(api, client, database, user, org, project, Guid.CreateVersion7(), _fixture.OwnerConnectionString(database));
        var module = Guid.CreateVersion7();
        var feature = Guid.CreateVersion7();
        await ExecuteAsync(world,
            """
            insert into public.feature_node (id, org_id, project_id, parent_id, kind, title, position) values
            (@module, @org, @project, null, 'module', 'Shop', 0),
            (@feature, @org, @project, @module, 'feature', 'Checkout', 0),
            (@category, @org, @project, @feature, 'category', 'Payment', 0)
            """,
            ("module", module), ("feature", feature), ("category", world.Category), ("org", world.Org), ("project", world.Project));
        return world;
    }

    private sealed record VersionRow(int VersionNo, string ChangeKind, string? Reason, Guid BatchId);

    private sealed record LineageRow(Guid FromItemId, Guid ToItemId, string Relation, Guid ChangeId, Guid BatchId);

    private sealed record World(
        TenancyApiFactory Api,
        HttpClient Client,
        string Database,
        Guid User,
        Guid Org,
        Guid Project,
        Guid Category,
        string OwnerConnectionString) : IAsyncDisposable
    {
        public Action<HttpRequestHeaders> Admin => TenancyApiFactory.Resolved(user: User, orgHeader: Org);

        public string Items => $"/v1/projects/{Project}/authoring/checklist-items";

        public string Changes => $"/v1/projects/{Project}/authoring/changes";

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Api.DisposeAsync();
        }
    }
}
