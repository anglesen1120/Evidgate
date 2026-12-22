using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

public sealed partial class HealingOptInEndpointTests
{
    private static readonly string[] AgentPermissions = ["artifact:write", "event:write", "job:claim", "job:execute"];

    private static object ProjectsBody(IReadOnlyCollection<Guid> projects, string provider = "mock") =>
        new { provider, scope = new { projects } };

    private async Task<long> AuditCountAsync(World world, string action) =>
        await _fixture.ScalarAsync<long>(
            world.Database,
            $"select count(*) from public.audit_log where org_id = '{world.Org:D}' and action = '{action}'");

    private async Task<AuditEntry> LatestAuditAsync(World world, string action)
    {
        var row = await _fixture.ScalarAsync<string>(
            world.Database,
            $$"""
            select actor_type || '|' || actor_id || '|' || coalesce(object_type, '-') || '|'
                   || coalesce(object_id, '-') || '|' || coalesce(metadata::text, '{}')
              from public.audit_log
             where org_id = '{{world.Org:D}}' and action = '{{action}}'
             order by seq desc limit 1
            """);
        row.ShouldNotBeNullOrEmpty($"an audit row for {action} must exist");

        var parts = row.Split('|', 5);
        using var metadata = JsonDocument.Parse(parts[4]);
        var root = metadata.RootElement;
        return new AuditEntry(
            parts[0],
            parts[1],
            parts[2],
            parts[3],
            root.TryGetProperty("provider", out var provider) ? provider.GetString() : null,
            root.TryGetProperty("status", out var status) ? status.GetString() : null,
            root.TryGetProperty("reason", out var reason) ? reason.GetString() : null);
    }

    [Fact]
    public async Task PermissionScope_Configure_Holds_Mutations_And_Triage_Holds_The_Read()
    {
        await using var world = await StartAsync();
        var created = await RequestAsync(world);
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var id = created.Id();

        var refused = new[]
        {
            await RequestAsync(world, As(world.Triage, world.Org)),
            await ApproveAsync(world, id, true, As(world.Triage, world.Org)),
            await RejectAsync(world, id, "triage caller", As(world.Triage, world.Org)),
            await RevokeAsync(world, id, "triage caller", As(world.Triage, world.Org)),
        };
        foreach (var answer in refused)
        {
            answer.Status.ShouldBe(HttpStatusCode.Forbidden);
            answer.ErrorCode.ShouldBe("forbidden");
        }

        (await StateAsync(world, id)).ShouldBe("requested");

        var triageList = await ListAsync(world, As(world.Triage, world.Org));
        triageList.Status.ShouldBe(HttpStatusCode.OK, triageList.ErrorMessage);
        triageList.Body.GetProperty("items").GetArrayLength().ShouldBe(1);

        var adminList = await ListAsync(world, As(world.Approver, world.Org));
        adminList.Status.ShouldBe(HttpStatusCode.Forbidden);
        adminList.ErrorCode.ShouldBe("forbidden");

        var rejected = await RejectAsync(world, id, "not needed");
        rejected.Status.ShouldBe(HttpStatusCode.OK, rejected.ErrorMessage);
    }

    [Fact]
    public async Task Mutations_Without_An_Idempotency_Key_Are_Refused_With_BadRequest()
    {
        await using var world = await StartAsync();
        var created = await RequestAsync(world);
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var id = created.Id();

        var request = await world.Client.SendAsync(
            HttpMethod.Post, Url(world), As(world.Requester, world.Org), RequestBody());
        var approve = await world.Client.SendAsync(
            HttpMethod.Post, Url(world, suffix: $"/{id:D}/approve"), As(world.Approver, world.Org),
            new { test_data_only_acknowledged = true });
        var reject = await world.Client.SendAsync(
            HttpMethod.Post, Url(world, suffix: $"/{id:D}/reject"), As(world.Approver, world.Org),
            new { reason = "not now" });
        var revoke = await world.Client.SendAsync(
            HttpMethod.Post, Url(world, suffix: $"/{id:D}/revoke"), As(world.Approver, world.Org),
            new { reason = "not yet" });

        foreach (var answer in new[] { request, approve, reject, revoke })
        {
            answer.Status.ShouldBe(HttpStatusCode.BadRequest);
            answer.ErrorCode.ShouldBe("request_invalid");
        }

        (await StateAsync(world, id)).ShouldBe("requested");
    }

    [Fact]
    public async Task Idempotency_Key_At_The_Length_Boundary_Is_Accepted_And_One_Longer_Refused()
    {
        await using var world = await StartAsync();
        var tooLongKey = await world.Client.SendAsync(
            HttpMethod.Post, Url(world), As(world.Requester, world.Org), RequestBody(), new string('k', 129));
        tooLongKey.Status.ShouldBe(HttpStatusCode.BadRequest);
        tooLongKey.ErrorCode.ShouldBe("request_invalid");

        var atBoundary = await world.Client.SendAsync(
            HttpMethod.Post, Url(world), As(world.Requester, world.Org), RequestBody(), new string('k', 128));
        atBoundary.Status.ShouldBe(HttpStatusCode.Created, atBoundary.ErrorMessage);
    }

    [Fact]
    public async Task Request_Replay_Same_Key_Returns_The_Original_And_A_Different_Body_Conflicts()
    {
        await using var world = await StartAsync();
        var key = NewKey();
        var first = await world.Client.SendAsync(
            HttpMethod.Post, Url(world), As(world.Requester, world.Org), RequestBody(), key);
        first.Status.ShouldBe(HttpStatusCode.Created, first.ErrorMessage);
        var firstId = first.Id();

        var replay = await world.Client.SendAsync(
            HttpMethod.Post, Url(world), As(world.Requester, world.Org), RequestBody(), key);
        replay.Status.ShouldBe(HttpStatusCode.Created, replay.ErrorMessage);
        replay.Id().ShouldBe(firstId);
        await using (var owner = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(world.Database)))
        {
            (await owner.ScalarAsync<long>(
                "select count(*) from public.healing_optin where org_id = @org", ("org", world.Org))).ShouldBe(1);
        }

        var conflict = await world.Client.SendAsync(
            HttpMethod.Post, Url(world), As(world.Requester, world.Org),
            RequestBody(project: world.Project), key);
        conflict.Status.ShouldBe(HttpStatusCode.Conflict);
        conflict.ErrorCode.ShouldBe("idempotency_conflict");
    }

    [Fact]
    public async Task Approve_Requires_A_True_Boolean_Acknowledgement_And_Is_Not_Repeatable()
    {
        await using var world = await StartAsync();
        var created = await RequestAsync(world);
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var id = created.Id();

        var missing = await world.Client.SendAsync(
            HttpMethod.Post, Url(world, suffix: $"/{id:D}/approve"), As(world.Approver, world.Org),
            new { }, NewKey());
        missing.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        missing.ErrorCode.ShouldBe("optin_invalid");

        var stringAck = await world.Client.SendAsync(
            HttpMethod.Post, Url(world, suffix: $"/{id:D}/approve"), As(world.Approver, world.Org),
            new { test_data_only_acknowledged = "true" }, NewKey());
        stringAck.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        stringAck.ErrorCode.ShouldBe("request_invalid");
        stringAck.Body.GetProperty("error").GetProperty("details")[0].GetProperty("path").GetString()
            .ShouldBe("/test_data_only_acknowledged");

        var falseAck = await ApproveAsync(world, id, false);
        falseAck.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        falseAck.ErrorCode.ShouldBe("optin_invalid");
        (await StateAsync(world, id)).ShouldBe("requested");

        var approved = await ApproveAsync(world, id, true);
        approved.Status.ShouldBe(HttpStatusCode.OK, approved.ErrorMessage);
        approved.Text("state").ShouldBe("active");
        approved.Text("approved_by").ShouldBe(world.Approver.ToString("D"));
        approved.Body.GetProperty("test_data_only_acknowledged").GetBoolean().ShouldBeTrue();

        var again = await ApproveAsync(world, id, true);
        again.Status.ShouldBe(HttpStatusCode.Conflict);
        again.ErrorCode.ShouldBe("optin_not_requested");

        var rejectActive = await RejectAsync(world, id, "too late");
        rejectActive.Status.ShouldBe(HttpStatusCode.Conflict);
        rejectActive.ErrorCode.ShouldBe("optin_not_requested");
    }

    [Fact]
    public async Task Close_Reasons_Are_Bounded_And_Revoke_Accepts_Only_Active_Consents()
    {
        await using var world = await StartAsync();
        var created = await RequestAsync(world);
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var id = created.Id();

        var missing = await world.Client.SendAsync(
            HttpMethod.Post, Url(world, suffix: $"/{id:D}/reject"), As(world.Approver, world.Org),
            new { }, NewKey());
        missing.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        missing.ErrorCode.ShouldBe("optin_invalid");
        missing.Body.GetProperty("error").GetProperty("details")[0].GetProperty("path").GetString()
            .ShouldBe("reason");

        var empty = await RejectAsync(world, id, string.Empty);
        empty.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        empty.ErrorCode.ShouldBe("optin_invalid");

        var tooLong = await RejectAsync(world, id, new string('r', 257));
        tooLong.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        tooLong.ErrorCode.ShouldBe("optin_invalid");
        (await StateAsync(world, id)).ShouldBe("requested");

        var revokePending = await RevokeAsync(world, id, "not active yet");
        revokePending.Status.ShouldBe(HttpStatusCode.Conflict);
        revokePending.ErrorCode.ShouldBe("optin_not_active");
        (await StateAsync(world, id)).ShouldBe("requested");

        var rejected = await RejectAsync(world, id, "not approved");
        rejected.Status.ShouldBe(HttpStatusCode.OK, rejected.ErrorMessage);
        var rejectAgain = await RejectAsync(world, id, "again");
        rejectAgain.Status.ShouldBe(HttpStatusCode.Conflict);
        rejectAgain.ErrorCode.ShouldBe("optin_not_requested");
        var revokeRejected = await RevokeAsync(world, id, "after reject");
        revokeRejected.Status.ShouldBe(HttpStatusCode.Conflict);
        revokeRejected.ErrorCode.ShouldBe("optin_not_active");

        var second = await RequestAsync(world);
        second.Status.ShouldBe(HttpStatusCode.Created, second.ErrorMessage);
        var secondId = second.Id();
        var approved = await ApproveAsync(world, secondId, true);
        approved.Status.ShouldBe(HttpStatusCode.OK, approved.ErrorMessage);

        var revoked = await RevokeAsync(world, secondId, "provider retired");
        revoked.Status.ShouldBe(HttpStatusCode.OK, revoked.ErrorMessage);
        revoked.Text("state").ShouldBe("revoked");
        var approveRevoked = await ApproveAsync(world, secondId, true);
        approveRevoked.Status.ShouldBe(HttpStatusCode.Conflict);
        approveRevoked.ErrorCode.ShouldBe("optin_not_requested");
    }

    [Fact]
    public async Task Every_Decision_Writes_One_Audit_Entry_With_The_Actor_And_Reason()
    {
        await using var world = await StartAsync();
        var created = await RequestAsync(world);
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var id = created.Id();
        var approved = await ApproveAsync(world, id, true);
        approved.Status.ShouldBe(HttpStatusCode.OK, approved.ErrorMessage);
        var revoked = await RevokeAsync(world, id, "provider retired");
        revoked.Status.ShouldBe(HttpStatusCode.OK, revoked.ErrorMessage);

        var requestEntry = await LatestAuditAsync(world, "healing.optin.request");
        requestEntry.ActorType.ShouldBe("user");
        requestEntry.ActorId.ShouldBe(world.Requester.ToString("D"));
        requestEntry.ObjectType.ShouldBe("healing_optin");
        requestEntry.ObjectId.ShouldBe(id.ToString("D"));
        requestEntry.Provider.ShouldBe("mock");
        requestEntry.Status.ShouldBe("requested");

        var approveEntry = await LatestAuditAsync(world, "healing.optin.approve");
        approveEntry.ActorType.ShouldBe("user");
        approveEntry.ActorId.ShouldBe(world.Approver.ToString("D"));
        approveEntry.ObjectId.ShouldBe(id.ToString("D"));
        approveEntry.Status.ShouldBe("active");

        var revokeEntry = await LatestAuditAsync(world, "healing.optin.revoke");
        revokeEntry.ActorType.ShouldBe("user");
        revokeEntry.ActorId.ShouldBe(world.Approver.ToString("D"));
        revokeEntry.ObjectType.ShouldBe("healing_optin");
        revokeEntry.ObjectId.ShouldBe(id.ToString("D"));
        revokeEntry.Provider.ShouldBe("mock");
        revokeEntry.Status.ShouldBe("revoked");
        revokeEntry.Reason.ShouldBe("provider retired");
        (await AuditCountAsync(world, "healing.optin.revoke")).ShouldBe(1);

        var second = await RequestAsync(world);
        second.Status.ShouldBe(HttpStatusCode.Created, second.ErrorMessage);
        var rejected = await RejectAsync(world, second.Id(), "not now");
        rejected.Status.ShouldBe(HttpStatusCode.OK, rejected.ErrorMessage);
        var rejectEntry = await LatestAuditAsync(world, "healing.optin.reject");
        rejectEntry.ActorId.ShouldBe(world.Approver.ToString("D"));
        rejectEntry.ObjectId.ShouldBe(second.Id().ToString("D"));
        rejectEntry.Status.ShouldBe("rejected");
        rejectEntry.Reason.ShouldBe("not now");
        (await AuditCountAsync(world, "healing.optin.reject")).ShouldBe(1);
    }

    [Fact]
    public async Task Agent_Identity_Is_Refused_Every_Command_And_Writes_Nothing()
    {
        await using var world = await StartAsync();
        var created = await RequestAsync(world);
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var id = created.Id();

        var agent = TenancyApiFactory.Resolved(
            orgHeader: world.Org,
            serviceOrg: world.Org,
            serviceProject: world.Project,
            servicePermissions: AgentPermissions);

        var request = await RequestAsync(world, agent);
        var list = await ListAsync(world, agent);
        var approve = await ApproveAsync(world, id, true, agent);
        var reject = await RejectAsync(world, id, "agent", agent);
        var revoke = await RevokeAsync(world, id, "agent", agent);

        foreach (var answer in new[] { request, list, approve, reject, revoke })
        {
            answer.Status.ShouldBe(HttpStatusCode.Forbidden);
            answer.ErrorCode.ShouldBe("forbidden");
        }

        (await StateAsync(world, id)).ShouldBe("requested");
        await using (var owner = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(world.Database)))
        {
            (await owner.ScalarAsync<long>(
                "select count(*) from public.healing_optin where org_id = @org", ("org", world.Org))).ShouldBe(1);
        }

        (await AuditCountAsync(world, "healing.optin.request")).ShouldBe(1);
        (await AuditCountAsync(world, "healing.optin.approve")).ShouldBe(0);
        (await AuditCountAsync(world, "healing.optin.reject")).ShouldBe(0);
        (await AuditCountAsync(world, "healing.optin.revoke")).ShouldBe(0);
    }

    [Fact]
    public async Task Scope_Boundaries_Accept_One_Hundred_Projects_And_Refuse_Every_Other_Shape()
    {
        await using var world = await StartAsync();
        var bulk = Enumerable.Range(0, 101).Select(_ => Guid.CreateVersion7()).ToArray();
        var values = string.Join(",", bulk.Select(g => $"('{g:D}', '{world.Org:D}', 'bulk', 'bulk-{g:D}')"));
        await _fixture.ExecuteAsync(
            world.Database,
            $"insert into public.project (id, org_id, name, slug) values {values};"
            + $"update public.project set status = 'deleted' where id = '{bulk[0]:D}';");
        var live = bulk.Skip(1).ToArray();

        var hundred = await world.Client.SendAsync(
            HttpMethod.Post, Url(world), As(world.Requester, world.Org), ProjectsBody(live), NewKey());
        hundred.Status.ShouldBe(HttpStatusCode.Created, hundred.ErrorMessage);
        var stored = hundred.Body.GetProperty("scope").GetProperty("projects").EnumerateArray()
            .Select(item => item.GetString()!).ToArray();
        stored.ShouldBe(live.Select(g => g.ToString("D")).OrderBy(s => s, StringComparer.Ordinal).ToArray());
        var rejected = await RejectAsync(world, hundred.Id(), "scope probe");
        rejected.Status.ShouldBe(HttpStatusCode.OK, rejected.ErrorMessage);

        var overflow = await world.Client.SendAsync(
            HttpMethod.Post, Url(world), As(world.Requester, world.Org), ProjectsBody(bulk), NewKey());
        overflow.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        overflow.ErrorCode.ShouldBe("optin_invalid");

        var duplicateProbe = new[]
        {
            await world.Client.SendAsync(
                HttpMethod.Post, Url(world), As(world.Requester, world.Org),
                new { provider = "mock", scope = new { projects = new[] { live[0], live[0], live[1] } } }, NewKey()),
            await world.Client.SendAsync(
                HttpMethod.Post, Url(world), As(world.Requester, world.Org),
                new { provider = "mock", scope = new { all = true, projects = new[] { live[0] } } }, NewKey()),
            await world.Client.SendAsync(
                HttpMethod.Post, Url(world), As(world.Requester, world.Org),
                new { provider = "mock", scope = new { all = false } }, NewKey()),
            await world.Client.SendAsync(
                HttpMethod.Post, Url(world), As(world.Requester, world.Org),
                new { provider = "mock", scope = new { projects = Array.Empty<Guid>() } }, NewKey()),
            await world.Client.SendAsync(
                HttpMethod.Post, Url(world), As(world.Requester, world.Org),
                new { provider = "mock", scope = new { all = true, note = "x" } }, NewKey()),
            await world.Client.SendAsync(
                HttpMethod.Post, Url(world), As(world.Requester, world.Org), ProjectsBody([bulk[0]]), NewKey()),
            await world.Client.SendAsync(
                HttpMethod.Post, Url(world), As(world.Requester, world.Org), ProjectsBody([Guid.CreateVersion7()]), NewKey()),
            await RequestAsync(world, provider: "other.example.test"),
            await RequestAsync(world, provider: "MOCK"),
        };
        var deduplicated = duplicateProbe[0];
        deduplicated.Status.ShouldBe(HttpStatusCode.Created, deduplicated.ErrorMessage);
        deduplicated.Body.GetProperty("scope").GetProperty("projects").GetArrayLength().ShouldBe(2);
        foreach (var answer in duplicateProbe.Skip(1))
        {
            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
            answer.ErrorCode.ShouldBe("optin_invalid");
        }

        var released = await RejectAsync(world, deduplicated.Id(), "scope probe");
        released.Status.ShouldBe(HttpStatusCode.OK, released.ErrorMessage);
        var single = await RequestAsync(world, project: world.Project);
        single.Status.ShouldBe(HttpStatusCode.Created, single.ErrorMessage);
    }

    [Fact]
    public async Task Window_Boundary_Request_Is_Shown_Expired_And_Never_Approvable()
    {
        await using var world = await StartAsync();
        var boundaryId = await SeedBoundaryRequestAsync(world, "mock", "now() - interval '30 days'", "now()");

        var list = await ListAsync(world);
        list.Status.ShouldBe(HttpStatusCode.OK, list.ErrorMessage);
        list.Body.GetProperty("items")[0].GetProperty("state").GetString().ShouldBe("expired");
        (await StateAsync(world, boundaryId)).ShouldBe("requested", "a list read never writes the expiry");

        var approve = await ApproveAsync(world, boundaryId, true);
        approve.Status.ShouldBe(HttpStatusCode.Conflict);
        approve.ErrorCode.ShouldBe("optin_not_requested");
        (await StateAsync(world, boundaryId)).ShouldBe("requested", "a refused command commits nothing");

        var staleId = await SeedBoundaryRequestAsync(world, "mock-stale", "now() - interval '2 hours'", "now() - interval '1 hour'");
        var reject = await RejectAsync(world, staleId, "stale");
        reject.Status.ShouldBe(HttpStatusCode.Conflict);
        reject.ErrorCode.ShouldBe("optin_not_requested");

        var fresh = await RequestAsync(world);
        fresh.Status.ShouldBe(HttpStatusCode.Created, fresh.ErrorMessage);
        (await StateAsync(world, boundaryId)).ShouldBe("expired");
        (await StateAsync(world, staleId)).ShouldBe("expired");
    }

    [Fact]
    public async Task A_Body_With_An_Unpaired_Surrogate_Is_Refused_And_Writes_Nothing()
    {
        await using var world = await StartAsync();

        // JsonContent would replace a lone surrogate, so the escape is sent as raw JSON.
        using var request = new HttpRequestMessage(HttpMethod.Post, Url(world));
        As(world.Requester, world.Org)(request.Headers);
        request.Headers.Add("Idempotency-Key", NewKey());
        request.Content = new StringContent(
            """{"provider":"\ud800","scope":{"all":true}}""", Encoding.UTF8, "application/json");
        using var response = await world.Client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await ListAsync(world)).Body.GetProperty("items").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task List_Refuses_Malformed_Cursors_And_Out_Of_Range_Limits()
    {
        await using var world = await StartAsync();
        var badLimit = await world.Client.SendAsync(
            HttpMethod.Get, Url(world) + "?limit=0", As(world.Triage, world.Org));
        badLimit.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        badLimit.ErrorCode.ShouldBe("request_invalid");

        var overLimit = await world.Client.SendAsync(
            HttpMethod.Get, Url(world) + "?limit=201", As(world.Triage, world.Org));
        overLimit.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        overLimit.ErrorCode.ShouldBe("request_invalid");

        var badCursor = await world.Client.SendAsync(
            HttpMethod.Get, Url(world) + "?cursor=not-a-cursor", As(world.Triage, world.Org));
        badCursor.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        badCursor.ErrorCode.ShouldBe("request_invalid");

        var nonNumeric = await world.Client.SendAsync(
            HttpMethod.Get, Url(world) + "?limit=abc", As(world.Triage, world.Org));
        nonNumeric.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        nonNumeric.ErrorCode.ShouldBe("request_invalid");

        var ok = await world.Client.SendAsync(
            HttpMethod.Get, Url(world) + "?limit=200", As(world.Triage, world.Org));
        ok.Status.ShouldBe(HttpStatusCode.OK, ok.ErrorMessage);
    }

    private async Task<Guid> SeedBoundaryRequestAsync(
        World world,
        string provider,
        string requestedAtSql,
        string expiresAtSql)
    {
        var id = Guid.CreateVersion7();
        await using var owner = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(world.Database));
        await owner.ExecuteAsync(
            $$"""
            insert into public.healing_optin
                (id, org_id, provider, scope, requested_by, requested_at, requested_expires_at)
            values (@id, @org_id, @provider, '{"all": true}'::jsonb, @requested_by, {{requestedAtSql}}, {{expiresAtSql}})
            """,
            ("id", id), ("org_id", world.Org), ("provider", provider), ("requested_by", world.Requester));
        await owner.CommitAsync();
        return id;
    }

    private sealed record AuditEntry(
        string ActorType,
        string ActorId,
        string ObjectType,
        string ObjectId,
        string? Provider,
        string? Status,
        string? Reason);
}
