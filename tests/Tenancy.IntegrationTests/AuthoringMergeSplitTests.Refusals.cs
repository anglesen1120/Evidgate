using System.Net;
using System.Net.Http.Headers;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Merge and split refusals: invalid batch reasons, stale or deleted sources, assigned
/// cases gone, retired cases and survivors, authorization, and the concurrency edges of the new structural changes.
/// </summary>
public sealed partial class AuthoringMergeSplitTests
{
    /// <summary>An invalid batch reason is 422 at <c>/reason</c> and leaves every row untouched; 500 code points is accepted.</summary>
    [Fact]
    public async Task Apply_InvalidBatchReasons_422_AndWriteNothing()
    {
        await using var world = await StartAsync();
        var original = await CreateItemAsync(world, "Original");
        var split = await QueueSplitAsync(world, original,
            new[] { new { title = "Part A" }, new { title = "Part B" } }, null);
        var etag = await SelectionEtagAsync(world, split);
        var auditBefore = await ApplyAuditCountAsync(world);

        foreach (var (reason, expected) in new (object Value, string Expected)[]
        {
            ("   ", "required"),
            (new string('a', 501), "too_long"),
            ("-----BEGIN " + "PRIVATE KEY-----", "secret_value_detected"),
            (42, "invalid_type"),
        })
        {
            var refused = await world.Client.SendAsync(
                HttpMethod.Post,
                $"{world.Changes}:apply",
                world.Admin,
                new Dictionary<string, object?> { ["change_ids"] = new[] { split }, ["reason"] = reason },
                NewKey(),
                etag);

            refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, refused.ErrorMessage);
            refused.ErrorCode.ShouldBe("request_invalid");
            Reasons(refused).ShouldContain(expected);
            Paths(refused).ShouldContain("/reason");
            (await TextAsync(world, "select state from public.authoring_change where id = @id", ("id", split))).ShouldBe("pending");
            (await CountAsync(world, "select count(*) from public.checklist_item where org_id = @org and project_id = @project", ("org", world.Org), ("project", world.Project))).ShouldBe(1);
            (await CountAsync(world, "select count(*) from public.checklist_item where id = @id and version = 1 and deleted_at is null and state = 'active'", ("id", original))).ShouldBe(1);
            (await CountAsync(world, "select count(*) from public.checklist_item_lineage where org_id = @org", ("org", world.Org))).ShouldBe(0);
            (await CountAsync(world, "select count(*) from public.authoring_version where org_id = @org", ("org", world.Org))).ShouldBe(1);
            (await ApplyAuditCountAsync(world)).ShouldBe(auditBefore);
        }

        // 500 code points is the accepted upper bound: the split lands and stores it on both new items.
        // Not a hex digit: a long hex run reads as a credential.
        var boundary = new string('z', 500);
        var accepted = await world.Client.SendAsync(
            HttpMethod.Post,
            $"{world.Changes}:apply",
            world.Admin,
            new Dictionary<string, object?> { ["change_ids"] = new[] { split }, ["reason"] = boundary },
            NewKey(),
            etag);
        accepted.Status.ShouldBe(HttpStatusCode.OK, accepted.ErrorMessage);
        foreach (var row in ResponseLineage(accepted))
        {
            (await VersionsAsync(world, row.To)).ShouldBe([new VersionRow(1, "create", boundary, accepted.Id("batch_id"))]);
        }
        (await CountAsync(world, "select count(*) from public.authoring_version where org_id = @org and char_length(reason) > 500", ("org", world.Org))).ShouldBe(0);
    }

    /// <summary>A merge source edited after queueing refuses the batch 412 at that source and writes nothing.</summary>
    [Fact]
    public async Task Apply_MergeSourceEditedAfterQueue_412_AndNothingWritten()
    {
        await using var world = await StartAsync();
        var survivor = await CreateItemAsync(world, "Survivor");
        var source = await CreateItemAsync(world, "Source");
        var caseId = await CreateCaseAsync(world, source);
        var change = await QueueMergeAsync(world, survivor, [source]);
        var etag = await SelectionEtagAsync(world, change);

        var edited = await world.Client.SendAsync(
            HttpMethod.Patch,
            $"{world.Items}/{source:D}",
            world.Admin,
            new { title = "Source edited" },
            NewKey(),
            "\"1\"");
        edited.Status.ShouldBe(HttpStatusCode.OK, edited.ErrorMessage);

        var refused = await ApplyAsync(world, etag, null, change);

        refused.Status.ShouldBe(HttpStatusCode.PreconditionFailed);
        Reasons(refused).ShouldContain("target_changed");
        Paths(refused).ShouldContain(source.ToString("D"));
        (await TextAsync(world, "select state from public.authoring_change where id = @id", ("id", change))).ShouldBe("pending");
        (await CountAsync(world, "select count(*) from public.checklist_item where id = @id and version = 2 and deleted_at is null", ("id", source))).ShouldBe(1);
        (await CountAsync(world, "select count(*) from public.manual_test_case where id = @id and checklist_item_id = @item and version = 1 and state = 'draft'", ("id", caseId), ("item", source))).ShouldBe(1);
        (await CountAsync(world, "select count(*) from public.checklist_item where id = @id and version = 1 and deleted_at is null", ("id", survivor))).ShouldBe(1);
        (await CountAsync(world, "select count(*) from public.authoring_version where entity_id = @id", ("id", source))).ShouldBe(2);
        (await CountAsync(world, "select count(*) from public.authoring_version where entity_id = @id", ("id", survivor))).ShouldBe(1);
        (await CountAsync(world, "select count(*) from public.checklist_item_lineage where org_id = @org", ("org", world.Org))).ShouldBe(0);
        (await ApplyAuditCountAsync(world)).ShouldBe(0);
    }

    /// <summary>A merge source deleted after queueing refuses the batch 412 at that source and writes nothing.</summary>
    [Fact]
    public async Task Apply_MergeSourceDeletedAfterQueue_412_AndNothingWritten()
    {
        await using var world = await StartAsync();
        var survivor = await CreateItemAsync(world, "Survivor");
        var source = await CreateItemAsync(world, "Source");
        var caseId = await CreateCaseAsync(world, source);
        var change = await QueueMergeAsync(world, survivor, [source]);
        var etag = await SelectionEtagAsync(world, change);

        await ExecuteAsync(world, "update public.checklist_item set deleted_at = now(), version = 2 where id = @id", ("id", source));

        var refused = await ApplyAsync(world, etag, null, change);

        refused.Status.ShouldBe(HttpStatusCode.PreconditionFailed);
        Reasons(refused).ShouldContain("target_deleted");
        Paths(refused).ShouldContain(source.ToString("D"));
        (await TextAsync(world, "select state from public.authoring_change where id = @id", ("id", change))).ShouldBe("pending");
        (await CountAsync(world, "select count(*) from public.checklist_item where id = @id and deleted_at is not null", ("id", source))).ShouldBe(1);
        (await CountAsync(world, "select count(*) from public.manual_test_case where id = @id and checklist_item_id = @item and version = 1", ("id", caseId), ("item", source))).ShouldBe(1);
        (await CountAsync(world, "select count(*) from public.checklist_item where id = @id and version = 1 and deleted_at is null", ("id", survivor))).ShouldBe(1);
        (await CountAsync(world, "select count(*) from public.authoring_version where org_id = @org", ("org", world.Org))).ShouldBe(3);
        (await CountAsync(world, "select count(*) from public.checklist_item_lineage where org_id = @org", ("org", world.Org))).ShouldBe(0);
        (await ApplyAuditCountAsync(world)).ShouldBe(0);
    }

    /// <summary>Split assignment to a case no longer live under the original is 422 at that change, nothing written.</summary>
    [Fact]
    public async Task Apply_AssignedCaseMovedAfterQueue_422_AndNothingWritten()
    {
        await using var world = await StartAsync();
        var original = await CreateItemAsync(world, "Original");
        var other = await CreateItemAsync(world, "Other");
        var caseId = await CreateCaseAsync(world, original);
        var split = await QueueSplitAsync(world, original,
            new[] { new { title = "Part A" }, new { title = "Part B" } },
            new[] { new { case_id = caseId, item_index = 1 } });

        await ExecuteAsync(world, "update public.manual_test_case set checklist_item_id = @other, version = 2 where id = @id", ("id", caseId), ("other", other));

        var refused = await ApplyAsync(world, await SelectionEtagAsync(world, split), null, split);

        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        refused.ErrorCode.ShouldBe("request_invalid");
        Reasons(refused).ShouldContain("payload_invalid");
        Paths(refused).ShouldContain("/change_ids/0");
        (await TextAsync(world, "select state from public.authoring_change where id = @id", ("id", split))).ShouldBe("pending");
        (await CountAsync(world, "select count(*) from public.checklist_item where org_id = @org and project_id = @project", ("org", world.Org), ("project", world.Project))).ShouldBe(2);
        (await CountAsync(world, "select count(*) from public.checklist_item where id = @id and version = 1 and deleted_at is null", ("id", original))).ShouldBe(1);
        (await CountAsync(world, "select count(*) from public.manual_test_case where id = @id and checklist_item_id = @item and version = 2", ("id", caseId), ("item", other))).ShouldBe(1);
        (await CountAsync(world, "select count(*) from public.authoring_version where org_id = @org", ("org", world.Org))).ShouldBe(3);
        (await CountAsync(world, "select count(*) from public.checklist_item_lineage where org_id = @org", ("org", world.Org))).ShouldBe(0);
        (await ApplyAuditCountAsync(world)).ShouldBe(0);
    }

    /// <summary>A retired case under a merge source, or a retired survivor taking a move, is the writer's 409.</summary>
    [Fact]
    public async Task Apply_RetiredCaseOrRetiredSurvivor_409_AndNothingWritten()
    {
        // A retired case is still a non-deleted case of the source, so the move refuses it and the batch rolls back.
        await using (var world = await StartAsync())
        {
            var survivor = await CreateItemAsync(world, "Survivor");
            var source = await CreateItemAsync(world, "Source");
            var caseId = await CreateCaseAsync(world, source);
            var change = await QueueMergeAsync(world, survivor, [source]);
            var etag = await SelectionEtagAsync(world, change);
            await ExecuteAsync(world, "update public.manual_test_case set state = 'retired' where id = @id", ("id", caseId));

            var refused = await ApplyAsync(world, etag, null, change);

            refused.Status.ShouldBe(HttpStatusCode.Conflict);
            refused.ErrorCode.ShouldBe("invalid_transition");
            Reasons(refused).ShouldBe(["target_retired"]);
            Paths(refused).ShouldBe(["/change_ids/0"]);
            (await TextAsync(world, "select state from public.authoring_change where id = @id", ("id", change))).ShouldBe("pending");
            (await CountAsync(world, "select count(*) from public.checklist_item where id = @survivor and version = 1 and deleted_at is null", ("survivor", survivor))).ShouldBe(1);
            (await CountAsync(world, "select count(*) from public.checklist_item where id = @source and version = 1 and deleted_at is null", ("source", source))).ShouldBe(1);
            (await CountAsync(world, "select count(*) from public.manual_test_case where id = @id and checklist_item_id = @item and version = 2 and state = 'retired'", ("id", caseId), ("item", source))).ShouldBe(1);
            (await CountAsync(world, "select count(*) from public.checklist_item_lineage where org_id = @org", ("org", world.Org))).ShouldBe(0);
            (await ApplyAuditCountAsync(world)).ShouldBe(0);
        }

        // A survivor already retired when the merge is queued cannot receive cases.
        await using (var world = await StartAsync())
        {
            var survivor = await CreateItemAsync(world, "Survivor");
            var source = await CreateItemAsync(world, "Source");
            var caseId = await CreateCaseAsync(world, source);
            await ExecuteAsync(world, "update public.checklist_item set state = 'retired' where id = @id", ("id", survivor));
            var change = await QueueMergeAsync(world, survivor, [source]);
            var etag = await SelectionEtagAsync(world, change);

            var refused = await ApplyAsync(world, etag, null, change);

            refused.Status.ShouldBe(HttpStatusCode.Conflict);
            refused.ErrorCode.ShouldBe("invalid_transition");
            Reasons(refused).ShouldBe(["target_retired"]);
            Paths(refused).ShouldBe(["/change_ids/0"]);
            (await TextAsync(world, "select state from public.authoring_change where id = @id", ("id", change))).ShouldBe("pending");
            (await CountAsync(world, "select count(*) from public.checklist_item where id = @id and version = 2 and deleted_at is null and state = 'retired'", ("id", survivor))).ShouldBe(1);
            (await CountAsync(world, "select count(*) from public.checklist_item where id = @id and version = 1 and deleted_at is null and state = 'active'", ("id", source))).ShouldBe(1);
            (await CountAsync(world, "select count(*) from public.manual_test_case where id = @id and checklist_item_id = @item and version = 1", ("id", caseId), ("item", source))).ShouldBe(1);
            (await CountAsync(world, "select count(*) from public.checklist_item_lineage where org_id = @org", ("org", world.Org))).ShouldBe(0);
            (await ApplyAuditCountAsync(world)).ShouldBe(0);
        }
    }

    /// <summary>A source restored after a merge can be merged into the same survivor again, with its own lineage.</summary>
    [Fact]
    public async Task Merge_RestoredSource_MergesIntoTheSameSurvivorAgain()
    {
        await using var world = await StartAsync();
        var survivor = await CreateItemAsync(world, "Survivor");
        var source = await CreateItemAsync(world, "Source");
        var first = await QueueMergeAsync(world, survivor, [source]);
        var applied = await ApplyAsync(world, await SelectionEtagAsync(world, first), null, first);
        applied.Status.ShouldBe(HttpStatusCode.OK, applied.ErrorMessage);

        var restored = await world.Client.SendAsync(
            HttpMethod.Post, $"{world.Items}/{source:D}/restore", world.Admin, new { }, NewKey(), "\"2\"");
        restored.Status.ShouldBe(HttpStatusCode.OK, restored.ErrorMessage);
        var second = await QueueMergeAsync(world, survivor, [source]);
        var again = await ApplyAsync(world, await SelectionEtagAsync(world, second), null, second);

        again.Status.ShouldBe(HttpStatusCode.OK, again.ErrorMessage);
        var lineage = await LineageAsync(world);
        lineage.Select(row => (row.FromItemId, row.ToItemId)).ShouldBe([(source, survivor), (source, survivor)]);
        lineage.Select(row => row.ChangeId).ShouldBe([first, second], ignoreOrder: true);
    }

    /// <summary>A split refusal names the change where the caller put it, not where the lock order put its row.</summary>
    [Fact]
    public async Task Split_AssignedCaseGone_NamesTheChangeInTheCallersOrder()
    {
        await using var world = await StartAsync();
        var commented = await CreateItemAsync(world, "Commented");
        var original = await CreateItemAsync(world, "Original");
        var caseId = await CreateCaseAsync(world, original);
        var queued = await QueueAsync(world, original, "split", new
        {
            new_items = new[] { new { title = "Part A" }, new { title = "Part B" } },
            case_assignments = new[] { new { case_id = caseId, item_index = 1 } },
        });
        queued.Status.ShouldBe(HttpStatusCode.Created, queued.ErrorMessage);
        var split = queued.Id("change_id");
        var comment = await QueueCommentAsync(world, commented, "note");
        var etag = await SelectionEtagAsync(world, split, comment);
        await ExecuteAsync(world, "update public.manual_test_case set deleted_at = now() where id = @id", ("id", caseId));

        var refused = await ApplyAsync(world, etag, null, split, comment);

        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        Paths(refused).ShouldBe(["/change_ids/0"]);
        Reasons(refused).ShouldBe(["payload_invalid"]);
    }

    /// <summary>A viewer is 403 on apply, and a change of another project/org is 404; neither writes.</summary>
    [Fact]
    public async Task Apply_Viewer403_ForeignOrg404_AndNothingWritten()
    {
        await using var world = await StartAsync();
        var survivor = await CreateItemAsync(world, "Survivor");
        var source = await CreateItemAsync(world, "Source");
        var change = await QueueMergeAsync(world, survivor, [source]);
        var etag = await SelectionEtagAsync(world, change);
        var viewer = await AddViewerAsync(world);

        var forbidden = await world.Client.SendAsync(
            HttpMethod.Post,
            $"{world.Changes}:apply",
            TenancyApiFactory.Resolved(user: viewer, orgHeader: world.Org),
            new { change_ids = new[] { change } },
            NewKey(),
            etag);
        forbidden.Status.ShouldBe(HttpStatusCode.Forbidden);
        forbidden.ErrorCode.ShouldBe("forbidden");
        (await TextAsync(world, "select state from public.authoring_change where id = @id", ("id", change))).ShouldBe("pending");
        (await CountAsync(world, "select count(*) from public.checklist_item where id = @id and version = 1 and deleted_at is null", ("id", survivor))).ShouldBe(1);
        (await CountAsync(world, "select count(*) from public.checklist_item where id = @id and version = 1 and deleted_at is null", ("id", source))).ShouldBe(1);
        (await CountAsync(world, "select count(*) from public.checklist_item_lineage where org_id = @org", ("org", world.Org))).ShouldBe(0);
        (await ApplyAuditCountAsync(world)).ShouldBe(0);

        await using var foreign = await StartAsync();
        var foreignSurvivor = await CreateItemAsync(foreign, "Foreign survivor");
        var foreignSource = await CreateItemAsync(foreign, "Foreign source");
        var foreignChange = await QueueMergeAsync(foreign, foreignSurvivor, [foreignSource]);

        var missing = await world.Client.SendAsync(
            HttpMethod.Post,
            $"{world.Changes}:apply",
            world.Admin,
            new { change_ids = new[] { foreignChange } },
            NewKey(),
            "\"order:sha256:" + new string('0', 64) + "\"");
        missing.Status.ShouldBe(HttpStatusCode.NotFound);
        missing.ErrorCode.ShouldBe("not_found");
        (await TextAsync(foreign, "select state from public.authoring_change where id = @id", ("id", foreignChange))).ShouldBe("pending");
        (await CountAsync(foreign, "select count(*) from public.checklist_item_lineage where org_id = @org", ("org", foreign.Org))).ShouldBe(0);
        (await ApplyAuditCountAsync(foreign)).ShouldBe(0);
    }

    /// <summary>Two concurrent applies over the same items in opposite change order both land without deadlock.</summary>
    [Fact]
    public async Task Apply_Concurrent_SelectionsOverSharedItems_BothComplete()
    {
        await using var world = await StartAsync();
        var first = await CreateItemAsync(world, "First");
        var second = await CreateItemAsync(world, "Second");
        var firstA = await QueueCommentAsync(world, first, "first A");
        var secondA = await QueueCommentAsync(world, second, "second A");
        var secondB = await QueueCommentAsync(world, second, "second B");
        var firstB = await QueueCommentAsync(world, first, "first B");
        var etagA = await SelectionEtagAsync(world, firstA, secondA);
        var etagB = await SelectionEtagAsync(world, secondB, firstB);

        var responses = await Task.WhenAll(
            ApplyAsync(world, etagA, null, firstA, secondA),
            ApplyAsync(world, etagB, null, secondB, firstB));

        responses.ShouldAllBe(row => row.Status == HttpStatusCode.OK);
        foreach (var applied in responses)
        {
            var batch = applied.Id("batch_id");
            (await CountAsync(world, "select count(*) from public.authoring_change where applied_batch_id = @batch and state = 'applied'", ("batch", batch))).ShouldBe(2);
        }
        (await ApplyAuditCountAsync(world)).ShouldBe(2);
    }

    /// <summary>Two sessions queueing overlapping structural changes cannot both leave a pending row.</summary>
    [Fact]
    public async Task Queue_OverlappingStructuralChanges_TwoSessions_OnlyOnePending()
    {
        await using var world = await StartAsync();
        var first = await CreateItemAsync(world, "First");
        var second = await CreateItemAsync(world, "Second");
        var third = await CreateItemAsync(world, "Third");

        var responses = await Task.WhenAll(
            QueueAsync(world, first, "merge", new { survivor_item_id = first, source_item_ids = new[] { first, second } }),
            QueueAsync(world, first, "split", new { new_items = new[] { new { title = "Part A" }, new { title = "Part B" } } }));

        responses.Count(row => row.Status == HttpStatusCode.Created).ShouldBe(1);
        var conflict = responses.Single(row => row.Status != HttpStatusCode.Created);
        conflict.Status.ShouldBe(HttpStatusCode.Conflict);
        conflict.ErrorCode.ShouldBe("invalid_transition");
        (await CountAsync(world, "select count(*) from public.authoring_change where org_id = @org and state = 'pending'", ("org", world.Org))).ShouldBe(1);
        (await CountAsync(world, "select count(*) from public.checklist_item where org_id = @org and project_id = @project", ("org", world.Org), ("project", world.Project))).ShouldBe(3);
        (await CountAsync(world, "select count(*) from public.checklist_item where id = @id and deleted_at is null and version = 1", ("id", third))).ShouldBe(1);
    }

    private static async Task<Guid> QueueCommentAsync(World world, Guid item, string body)
    {
        var queued = await QueueAsync(world, item, "comment", new { body });
        queued.Status.ShouldBe(HttpStatusCode.Created, queued.ErrorMessage);
        return queued.Id("change_id");
    }

    private static Task<long> ApplyAuditCountAsync(World world) =>
        CountAsync(world, "select count(*) from public.audit_log where org_id = @org and action = 'authoring.change.apply'", ("org", world.Org));

    private static IReadOnlyList<string> Reasons(ApiAnswer answer) =>
        [.. answer.Body.GetProperty("error").GetProperty("details").EnumerateArray().Select(detail => detail.GetProperty("reason").GetString()!)];

    private static IReadOnlyList<string?> Paths(ApiAnswer answer) =>
        [.. answer.Body.GetProperty("error").GetProperty("details").EnumerateArray().Select(detail => detail.GetProperty("path").GetString())];

    private async Task<Guid> AddViewerAsync(World world)
    {
        var user = Guid.CreateVersion7();
        var membership = Guid.CreateVersion7();
        await _fixture.ExecuteAsync(
            world.Database,
            $"""
            insert into public."user" (id, email) values ('{user}', 'viewer-{user:N}@example.test');
            insert into public.membership (id, org_id, user_id, invited_email, status)
            values ('{membership}', '{world.Org}', '{user}', 'viewer-{user:N}@example.test', 'active')
            """);
        var role = await _fixture.ScalarAsync<Guid>(
            world.Database, "select id from public.role where code = 'viewer' and org_id is null");
        var granted = await world.Client.SendAsync(
            HttpMethod.Post, $"/v1/orgs/{world.Org}/memberships/{membership}/roles", world.Admin, new { role_id = role }, NewKey());
        granted.Status.ShouldBe(HttpStatusCode.OK, granted.ErrorMessage);
        return user;
    }
}
