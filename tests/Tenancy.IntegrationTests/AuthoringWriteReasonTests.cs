using System.Net;
using System.Net.Http.Headers;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The optional <c>reason</c> of route 15 and the four restore routes (6, 11, 18, 24): accepted text is stored on the
/// version the action writes and shown by the versions list, a refused one writes nothing and never reaches audit rows,
/// and a request without the body keeps the behaviour it had.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AuthoringWriteReasonTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    /// <summary>Wires the shared PostgreSQL fixture and the host pool.</summary>
    /// <param name="fixture">The PostgreSQL fixture of the collection.</param>
    /// <param name="hosts">The pooled host factory.</param>
    public AuthoringWriteReasonTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) => (_fixture, _hosts) = (fixture, hosts);

    // Assembled so the repository secret scan does not read the test as a key.
    private static readonly string SecretReason = "-----BEGIN " + "PRIVATE KEY-----";

    /// <summary>Route 15: the save stores the reason on its new version; a no-op commit writes no version and keeps none.</summary>
    [Fact]
    public async Task Save_StoresReasonOnItsVersion_NoOpKeepsNothing_OmittedStaysNull()
    {
        await using var world = await StartAsync();
        var (_, caseId) = await SeedCaseAsync(world);
        var path = world.Case(caseId);
        var reason = "clarify the card step " + Guid.NewGuid().ToString("N")[..8];

        var saved = await world.Client.SendAsync(
            HttpMethod.Patch, path, world.As, new { title = "Pay with a stored card", reason }, NewKey(), "\"1\"");

        saved.Status.ShouldBe(HttpStatusCode.OK, saved.ErrorMessage);
        saved.Body.GetProperty("version").GetInt32().ShouldBe(2);
        (await VersionsAsync(world, "manual_test_case", caseId)).ShouldContain(row =>
            row.VersionNo == 2 && row.ChangeKind == "update" && row.Reason == reason);
        (await AuditMentionsAsync(world, reason)).ShouldBe(0, "the reason never enters audit metadata");

        var noOp = await world.Client.SendAsync(
            HttpMethod.Patch, path, world.As, new { title = "Pay with a stored card", reason = "not kept on a no-op" }, NewKey(), "\"2\"");

        noOp.Status.ShouldBe(HttpStatusCode.OK);
        noOp.Body.GetProperty("changed").GetBoolean().ShouldBeFalse();
        (await VersionCountAsync(world, caseId)).ShouldBe(2, "a no-op save writes no version and keeps no reason");
        (await AuditMentionsAsync(world, "not kept on a no-op")).ShouldBe(0);

        var omitted = await world.Client.SendAsync(
            HttpMethod.Patch, path, world.As, new { title = "Pay with a new card" }, NewKey(), "\"2\"");

        omitted.Status.ShouldBe(HttpStatusCode.OK);
        omitted.Body.GetProperty("version").GetInt32().ShouldBe(3);
        (await VersionsAsync(world, "manual_test_case", caseId)).ShouldContain(row =>
            row.VersionNo == 3 && row.Reason == null);
    }

    /// <summary>Each of the four restore routes stores its reason on the new <c>restore</c> version the versions list shows.</summary>
    /// <param name="scenario">Which restore route the case drives.</param>
    [Theory]
    [InlineData("node")]
    [InlineData("item")]
    [InlineData("case")]
    [InlineData("version")]
    public async Task Restore_StoresReasonOnTheNewVersion(string scenario)
    {
        await using var world = await StartAsync();
        var node = await CreateNodeAsync(world);
        var item = await CreateItemAsync(world, node);
        var caseId = await CreateCaseAsync(world, item);
        // A node or item with live children cannot be deleted, so those two scenarios get empty ones.
        var emptyNode = await CreateNodeAsync(world);
        var emptyItem = await CreateItemAsync(world, node);
        var target = scenario switch
        {
            "node" => (Url: world.Node(emptyNode), Kind: "feature_node", Id: emptyNode),
            "item" => (Url: world.Item(emptyItem), Kind: "checklist_item", Id: emptyItem),
            _ => (Url: world.Case(caseId), Kind: "manual_test_case", Id: caseId),
        };
        var reason = $"restored by {scenario} {Guid.NewGuid().ToString("N")[..8]}";

        // Make the target a tombstone (version 2) so the restore has something to bring back.
        (await world.Client.SendAsync(
            HttpMethod.Delete, target.Url, world.As, idempotencyKey: NewKey(), ifMatch: "\"1\"")).Status
            .ShouldBe(HttpStatusCode.NoContent);

        var restoreUrl = scenario == "version"
            ? $"/v1/projects/{world.Project:D}/authoring/versions/{(await VersionIdAsync(world, target.Id, 1)):D}/restore"
            : world.Restore(target.Url);
        var restored = scenario == "version"
            ? await world.Client.SendAsync(HttpMethod.Post, restoreUrl, world.As, new { reason }, NewKey())
            : await world.Client.SendAsync(HttpMethod.Post, restoreUrl, world.As, new { reason }, NewKey(), "\"2\"");

        restored.Status.ShouldBe(HttpStatusCode.OK, restored.ErrorMessage);
        restored.Body.GetProperty("version").GetInt32().ShouldBe(3);
        (await VersionsAsync(world, target.Kind, target.Id)).ShouldContain(row =>
            row.VersionNo == 3 && row.ChangeKind == "restore" && row.Reason == reason);
        (await AuditMentionsAsync(world, reason)).ShouldBe(0, "the reason never enters audit metadata");
    }

    /// <summary>An illegal reason on the save or any restore is 422 <c>/reason</c>, writes no version and leaves no audit row.</summary>
    [Fact]
    public async Task InvalidReasons_AreRefused_AndWriteNothing()
    {
        await using var world = await StartAsync();
        var (_, caseId) = await SeedCaseAsync(world);
        var invalid = new (string Label, object? Reason, string Expected)[]
        {
            ("blank", "   ", "required"),
            ("501 code points", new string('a', 501), "too_long"),
            ("secret-shaped", SecretReason, "secret_value_detected"),
            ("non-string", 42, "invalid_type"),
        };

        var auditsBefore = await AuditCountAsync(world);
        foreach (var (label, reason, expected) in invalid)
        {
            var refused = await world.Client.SendAsync(
                HttpMethod.Patch, world.Case(caseId), world.As, new { title = "changed", reason }, NewKey(), "\"1\"");

            refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, label);
            refused.ErrorCode.ShouldBe("request_invalid", label);
            refused.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
                detail.GetProperty("path").GetString() == "/reason"
                && detail.GetProperty("reason").GetString() == expected, label);
        }

        (await VersionCountAsync(world, caseId)).ShouldBe(1, "a refused save writes no version");
        (await _fixture.ScalarAsync<string>(
            world.Database, $"select title from public.manual_test_case where id = '{caseId:D}'")).ShouldBe("Pay with a card");
        (await AuditCountAsync(world)).ShouldBe(auditsBefore, "a refused save writes no audit row");

        // The same refusals on the four restore routes write nothing either: the tombstone stays at version 2.
        var node = await CreateNodeAsync(world);
        var holder = await CreateNodeAsync(world);
        var item = await CreateItemAsync(world, holder);
        var caseId2 = await CreateCaseAsync(world, await CreateItemAsync(world, holder));
        var targets = new (string Label, string Url, string? IfMatch, string Kind, Guid Id)[]
        {
            ("node", world.Restore(world.Node(node)), "\"2\"", "feature_node", node),
            ("item", world.Restore(world.Item(item)), "\"2\"", "checklist_item", item),
            ("case", world.Restore(world.Case(caseId2)), "\"2\"", "manual_test_case", caseId2),
        };
        foreach (var target in targets)
        {
            (await world.Client.SendAsync(
                HttpMethod.Delete, target.Url[..^"/restore".Length], world.As, idempotencyKey: NewKey(), ifMatch: "\"1\"")).Status
                .ShouldBe(HttpStatusCode.NoContent);
        }

        var versionUrl = $"/v1/projects/{world.Project:D}/authoring/versions/{(await VersionIdAsync(world, caseId2, 1)):D}/restore";

        var auditsBeforeRestore = await AuditCountAsync(world);
        foreach (var (label, reason, expected) in invalid)
        {
            foreach (var target in targets)
            {
                var refused = await world.Client.SendAsync(
                    HttpMethod.Post, target.Url, world.As, new { reason }, NewKey(), target.IfMatch);

                refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, $"{label} on {target.Label}");
                refused.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
                    detail.GetProperty("path").GetString() == "/reason"
                    && detail.GetProperty("reason").GetString() == expected, $"{label} on {target.Label}");
                (await VersionCountAsync(world, target.Id)).ShouldBe(2, $"{label} on {target.Label} writes no version");
            }

            var refusedVersion = await world.Client.SendAsync(
                HttpMethod.Post, versionUrl, world.As, new { reason }, NewKey());

            refusedVersion.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, $"{label} on version");
        }

        (await AuditCountAsync(world)).ShouldBe(auditsBeforeRestore, "refused restores write no audit row");
    }

    /// <summary>No body keeps the old behaviour; an unknown member is 422 and a body over the route cap is 413.</summary>
    [Fact]
    public async Task RestoreWithoutBody_Succeeds_UnknownMember422_AndOversize413()
    {
        await using var world = await StartAsync();
        var node = await CreateNodeAsync(world);
        (await world.Client.SendAsync(
            HttpMethod.Delete, world.Node(node), world.As, idempotencyKey: NewKey(), ifMatch: "\"1\"")).Status
            .ShouldBe(HttpStatusCode.NoContent);
        var url = world.Restore(world.Node(node));

        var unknown = await world.Client.SendAsync(
            HttpMethod.Post, url, world.As, new { reason = "ok", unexpected = "x" }, NewKey(), "\"2\"");

        unknown.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        unknown.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
            detail.GetProperty("path").GetString() == "/unexpected");

        var oversize = await world.Client.SendAsync(
            HttpMethod.Post, url, world.As, new { reason = new string('a', 70_000) }, NewKey(), "\"2\"");

        oversize.Status.ShouldBe((HttpStatusCode)413, "the body cap is 64 KiB");
        (await VersionCountAsync(world, node)).ShouldBe(2, "neither refused body writes a version");

        var noBody = await world.Client.SendAsync(HttpMethod.Post, url, world.As, idempotencyKey: NewKey(), ifMatch: "\"2\"");

        noBody.Status.ShouldBe(HttpStatusCode.OK, noBody.ErrorMessage);
        noBody.Body.GetProperty("version").GetInt32().ShouldBe(3);
        (await VersionsAsync(world, "feature_node", node)).ShouldContain(row =>
            row.VersionNo == 3 && row.ChangeKind == "restore" && row.Reason == null);
    }

    /// <summary>The idempotency fingerprint covers the reason: a replay with another reason is a conflict.</summary>
    [Fact]
    public async Task Restore_RetryWithAnotherReason_IsIdempotencyConflict()
    {
        await using var world = await StartAsync();
        var node = await CreateNodeAsync(world);
        (await world.Client.SendAsync(
            HttpMethod.Delete, world.Node(node), world.As, idempotencyKey: NewKey(), ifMatch: "\"1\"")).Status
            .ShouldBe(HttpStatusCode.NoContent);
        var url = world.Restore(world.Node(node));
        var key = NewKey();

        var first = await world.Client.SendAsync(HttpMethod.Post, url, world.As, new { reason = "first reason" }, key, "\"2\"");
        first.Status.ShouldBe(HttpStatusCode.OK, first.ErrorMessage);

        var replay = await world.Client.SendAsync(HttpMethod.Post, url, world.As, new { reason = "first reason" }, key, "\"2\"");
        replay.Status.ShouldBe(HttpStatusCode.OK);
        replay.Body.GetProperty("version").GetInt32().ShouldBe(3);

        var conflict = await world.Client.SendAsync(HttpMethod.Post, url, world.As, new { reason = "different reason" }, key, "\"2\"");
        conflict.Status.ShouldBe(HttpStatusCode.Conflict);
        conflict.ErrorCode.ShouldBe("idempotency_conflict");
        (await VersionCountAsync(world, node)).ShouldBe(3);
    }

    // ------------------------------------------------------------------ helpers

    private sealed record World(TenancyApiFactory Api, HttpClient Client, string Database, Guid User, Guid Org, Guid Project) : IAsyncDisposable
    {
        /// <summary>The founder's headers.</summary>
        public Action<HttpRequestHeaders> As => TenancyApiFactory.Resolved(user: User, orgHeader: Org);

        /// <summary>The authoring group of the project.</summary>
        public string Authoring => $"/v1/projects/{Project:D}/authoring";

        /// <summary>Route 3/5/6 for one node.</summary>
        /// <param name="node">The node.</param>
        public string Node(Guid node) => $"{Authoring}/nodes/{node:D}";

        /// <summary>Route 9/10/11 for one item.</summary>
        /// <param name="item">The item.</param>
        public string Item(Guid item) => $"{Authoring}/checklist-items/{item:D}";

        /// <summary>Route 15/16/18 for one case.</summary>
        /// <param name="caseId">The case.</param>
        public string Case(Guid caseId) => $"{Authoring}/manual-cases/{caseId:D}";

        /// <summary>Route 6, 11 or 18 for the entity at <paramref name="url"/>.</summary>
        /// <param name="url">The entity's own url.</param>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Read as world.Restore(url) next to the other route builders of this fixture.")]
        public string Restore(string url) => $"{url}/restore";

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Api.DisposeAsync();
        }
    }

    private sealed record VersionRow(int VersionNo, string ChangeKind, string? Reason);

    private async Task<World> StartAsync()
    {
        var database = await _fixture.SharedDatabaseAsync();
        var api = TenancyApiFactory.RealResolver(_fixture.AppConnectionString(database));
        var client = api.CreateClient();
        var user = Guid.CreateVersion7();
        var org = await CreateOrgAsync(client, user, Unique.Slug("reason"));
        var project = await CreateProjectAsync(client, user, org, Unique.Slug("authoring"));
        return new World(api, client, database, user, org, project);
    }

    /// <summary>A new empty category under its own module and feature; items sit only in categories.</summary>
    private static async Task<Guid> CreateNodeAsync(World world)
    {
        Guid? parent = null;
        foreach (var kind in new[] { "module", "feature", "category" })
        {
            var created = await world.Client.SendAsync(
                HttpMethod.Post, world.Authoring + "/nodes", world.As, new { parent_id = parent, kind, title = Unique.Slug(kind) }, NewKey());
            created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
            parent = created.Id("node_id");
        }

        return parent!.Value;
    }

    private static async Task<Guid> CreateItemAsync(World world, Guid node)
    {
        var created = await world.Client.SendAsync(
            HttpMethod.Post, world.Authoring + "/checklist-items", world.As, new { node_id = node, title = "Pay online", priority = "high" }, NewKey());
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        return created.Id("item_id");
    }

    private static async Task<Guid> CreateCaseAsync(World world, Guid item)
    {
        var created = await world.Client.SendAsync(
            HttpMethod.Post,
            world.Authoring + "/manual-cases",
            world.As,
            new
            {
                checklist_item_id = item,
                title = "Pay with a card",
                steps = new[] { new { no = 1, action = "Open the cart", expected = "The cart is shown" } },
                priority = "high",
            },
            NewKey());
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        return created.Id("case_id");
    }

    private static async Task<(Guid Node, Guid CaseId)> SeedCaseAsync(World world)
    {
        var node = await CreateNodeAsync(world);
        var item = await CreateItemAsync(world, node);
        return (node, await CreateCaseAsync(world, item));
    }

    private async Task<Guid> VersionIdAsync(World world, Guid entityId, int versionNo) =>
        await _fixture.ScalarAsync<Guid>(
            world.Database,
            $"select id from public.authoring_version where entity_id = '{entityId:D}' and version_no = {versionNo}");

    private async Task<int> VersionCountAsync(World world, Guid entityId) =>
        await _fixture.ScalarAsync<int>(
            world.Database, $"select count(*)::int from public.authoring_version where entity_id = '{entityId:D}'");

    private static async Task<VersionRow[]> VersionsAsync(World world, string kind, Guid entityId)
    {
        var answer = await world.Client.SendAsync(
            HttpMethod.Get,
            $"{world.Authoring}/versions?entity_kind={kind}&entity_id={entityId:D}&limit=50",
            world.As);

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        return [.. answer.Body.GetProperty("items").EnumerateArray().Select(item => new VersionRow(
            item.GetProperty("version_no").GetInt32(),
            item.GetProperty("change_kind").GetString()!,
            item.TryGetProperty("reason", out var reason) && reason.ValueKind == System.Text.Json.JsonValueKind.String
                ? reason.GetString()
                : null))];
    }

    private async Task<int> AuditCountAsync(World world) =>
        await _fixture.ScalarAsync<int>(
            world.Database, $"select count(*)::int from public.audit_log where org_id = '{world.Org:D}'");

    private async Task<int> AuditMentionsAsync(World world, string text) =>
        await _fixture.ScalarAsync<int>(
            world.Database,
            $"select count(*)::int from public.audit_log where org_id = '{world.Org:D}' and coalesce(metadata::text, '') like '%' || '{text.Replace("'", "''", StringComparison.Ordinal)}' || '%'");
}
