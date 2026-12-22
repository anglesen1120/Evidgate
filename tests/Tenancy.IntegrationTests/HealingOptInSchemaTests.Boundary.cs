using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class HealingOptInSchemaTests
{
    [Fact]
    public async Task Scope_Accepts_Hundred_Projects_And_Refuses_One_Hundred_One()
    {
        var world = await SeedAsync();
        var requester = Guid.CreateVersion7();
        var ids = Enumerable.Range(0, 101).Select(_ => Guid.CreateVersion7()).ToArray();
        static string Json(Guid[] all, int count) =>
            "{\"projects\":[" + string.Join(',', all.Take(count).Select(id => $"\"{id:D}\"")) + "]}";

        await using (var app = await TenantScope.BeginAsync(App(world), world.OrgA))
        {
            await InsertRequestAsync(
                app, world.OrgA, Guid.CreateVersion7(), requester, "mock-100", scopeJson: Json(ids, 100));
            await app.CommitAsync();
        }

        await using var tooMany = await TenantScope.BeginAsync(App(world), world.OrgA);
        var error = await Should.ThrowAsync<PostgresException>(() => InsertRequestAsync(
            tooMany, world.OrgA, Guid.CreateVersion7(), requester, "mock-101", scopeJson: Json(ids, 101)));
        error.SqlState.ShouldBe("23514");
    }

    [Fact]
    public async Task Approval_At_The_Expiry_Boundary_And_Without_Acknowledgement_Are_Refused()
    {
        var world = await SeedAsync();
        var requester = Guid.CreateVersion7();
        var approver = Guid.CreateVersion7();
        var boundaryId = Guid.CreateVersion7();

        await using (var app = await TenantScope.BeginAsync(App(world), world.OrgA))
        {
            // now() is the transaction timestamp, so requested_expires_at = now() is exactly the window boundary.
            await app.ExecuteAsync(
                """
                insert into public.healing_optin
                    (id, org_id, provider, scope, requested_by, requested_at, requested_expires_at)
                values (@id, @org_id, 'mock-edge-boundary', '{"all": true}'::jsonb, @requested_by,
                        now() - interval '30 days', now())
                """,
                ("id", boundaryId), ("org_id", world.OrgA), ("requested_by", requester));
            (await app.ScalarAsync<long>(
                "select count(*) from public.healing_optin where id = @id", ("id", boundaryId))).ShouldBe(1);
            var boundary = await Should.ThrowAsync<PostgresException>(() => ApproveRowAsync(app, boundaryId, approver));
            boundary.SqlState.ShouldBe("23514");
        }

        var beforeId = Guid.CreateVersion7();
        await using (var app = await TenantScope.BeginAsync(App(world), world.OrgA))
        {
            await app.ExecuteAsync(
                """
                insert into public.healing_optin
                    (id, org_id, provider, scope, requested_by, requested_at, requested_expires_at)
                values (@id, @org_id, 'mock-edge-before', '{"all": true}'::jsonb, @requested_by,
                        now() - interval '30 days', now() + interval '1 second')
                """,
                ("id", beforeId), ("org_id", world.OrgA), ("requested_by", requester));
            (await ApproveRowAsync(app, beforeId, approver)).ShouldBe(1);
            await app.CommitAsync();
        }

        var noAckId = Guid.CreateVersion7();
        await using (var app = await TenantScope.BeginAsync(App(world), world.OrgA))
        {
            await InsertRequestAsync(app, world.OrgA, noAckId, requester, "mock-edge-noack");
            await app.CommitAsync();
        }

        await using var unacknowledged = await TenantScope.BeginAsync(App(world), world.OrgA);
        var refused = await Should.ThrowAsync<PostgresException>(() => unacknowledged.ExecuteAsync(
            """
            update public.healing_optin
               set state = 'active', approved_by = @approver, approved_at = now(),
                   test_data_only_acknowledged = false
             where id = @id
            """,
            ("id", noAckId), ("approver", approver)));
        refused.SqlState.ShouldBe("23514");
    }

    [Fact]
    public async Task Revoking_A_Request_Or_Reopening_A_Closed_Consent_Is_Refused_By_The_Trigger()
    {
        var world = await SeedAsync();
        var requester = Guid.CreateVersion7();
        var approver = Guid.CreateVersion7();
        var rejectedId = Guid.CreateVersion7();
        var activeId = Guid.CreateVersion7();
        var requestedId = Guid.CreateVersion7();

        await using (var app = await TenantScope.BeginAsync(App(world), world.OrgA))
        {
            await InsertRequestAsync(app, world.OrgA, rejectedId, requester, "mock-trans-rejected");
            await app.ExecuteAsync(
                """
                update public.healing_optin
                   set state = 'rejected', closed_by = @by, closed_at = now(), close_reason = 'no'
                 where id = @id
                """,
                ("by", approver), ("id", rejectedId));
            await InsertRequestAsync(app, world.OrgA, activeId, requester, "mock-trans-active");
            await ApproveRowAsync(app, activeId, approver);
            await InsertRequestAsync(app, world.OrgA, requestedId, requester, "mock-trans-requested");
            await app.CommitAsync();
        }

        // Rejecting is final: a rejected consent cannot become active.
        await using (var app = await TenantScope.BeginAsync(App(world), world.OrgA))
        {
            var error = await Should.ThrowAsync<PostgresException>(() => ApproveRowAsync(app, rejectedId, approver));
            error.SqlState.ShouldBe("23514");
        }

        // An active consent cannot be edited back or have its approval replaced.
        await using (var app = await TenantScope.BeginAsync(App(world), world.OrgA))
        {
            var error = await Should.ThrowAsync<PostgresException>(() => app.ExecuteAsync(
                "update public.healing_optin set approved_by = @other where id = @id",
                ("other", Guid.CreateVersion7()), ("id", activeId)));
            error.SqlState.ShouldBe("23514");
        }

        // A pending request is closed by reject or expiry, never revoked directly.
        await using (var app = await TenantScope.BeginAsync(App(world), world.OrgA))
        {
            var error = await Should.ThrowAsync<PostgresException>(() => app.ExecuteAsync(
                """
                update public.healing_optin
                   set state = 'revoked', revoked_by = @by, revoked_at = now(), revoke_reason = 'direct'
                 where id = @id
                """,
                ("by", approver), ("id", requestedId)));
            error.SqlState.ShouldBe("23514");
        }

        // The app role cannot rewrite what was requested; the owner is refused by the trigger too.
        await using (var app = await TenantScope.BeginAsync(App(world), world.OrgA))
        {
            var denied = await Should.ThrowAsync<PostgresException>(() => app.ExecuteAsync(
                "update public.healing_optin set provider = 'other' where id = @id", ("id", requestedId)));
            denied.SqlState.ShouldBe("42501");
        }

        await using var owner = await TenantScope.BeginAsync(Owner(world));
        var immutable = await Should.ThrowAsync<PostgresException>(() => owner.ExecuteAsync(
            "update public.healing_optin set scope = @scope::jsonb where id = @id",
            ("scope", $"{{\"projects\": [\"{world.ProjectA:D}\"]}}"), ("id", requestedId)));
        immutable.SqlState.ShouldBe("23514");
    }

    [Fact]
    public async Task Evidence_Is_Tenant_Isolated_With_The_App_Role()
    {
        var world = await SeedAsync();
        var optinId = await RequestAsync(world, world.OrgA, "mock-evidence-tenant");
        var approver = Guid.CreateVersion7();
        await using (var app = await TenantScope.BeginAsync(App(world), world.OrgA))
        {
            await ApproveRowAsync(app, optinId, approver);
            await app.CommitAsync();
        }

        var callId = Guid.CreateVersion7();
        await using (var owner = await TenantScope.BeginAsync(Owner(world)))
        {
            await owner.ExecuteAsync(
                """
                insert into public.healing_llm_call (id, org_id, project_id, purpose, model, prompt_version, status)
                values (@id, @org_id, @project_id, 'authoring_generation', 'probe-model', 'v1', 'ok')
                """,
                ("id", callId), ("org_id", world.OrgA), ("project_id", world.ProjectA));
            await owner.CommitAsync();
        }

        await using (var app = await TenantScope.BeginAsync(App(world), world.OrgA))
        {
            await app.ExecuteAsync(
                """
                insert into public.cross_border_transfer_evidence
                    (id, org_id, project_id, provider, optin_id, call_id, redaction_report_hash, data_categories)
                values (@id, @org_id, @project_id, 'mock-evidence-tenant', @optin_id, @call_id, @hash,
                        array['authoring_generation'])
                """,
                ("id", Guid.CreateVersion7()), ("org_id", world.OrgA), ("project_id", world.ProjectA),
                ("optin_id", optinId), ("call_id", callId), ("hash", "sha256:" + new string('b', 64)));
            (await app.ScalarAsync<long>("select count(*) from public.cross_border_transfer_evidence")).ShouldBe(1);
            await app.CommitAsync();
        }

        await using var foreign = await TenantScope.BeginAsync(App(world), world.OrgB);
        (await foreign.ScalarAsync<long>("select count(*) from public.cross_border_transfer_evidence")).ShouldBe(0);
        (await foreign.ScalarAsync<long>(
            "select count(*) from public.cross_border_transfer_evidence where org_id = @org_id", ("org_id", world.OrgA)))
            .ShouldBe(0);
        var crossWrite = await Should.ThrowAsync<PostgresException>(() => foreign.ExecuteAsync(
            """
            insert into public.cross_border_transfer_evidence
                (id, org_id, project_id, provider, optin_id, call_id, redaction_report_hash, data_categories)
            values (@id, @org_id, @project_id, 'mock-evidence-tenant', @optin_id, @call_id, @hash,
                    array['authoring_generation'])
            """,
            ("id", Guid.CreateVersion7()), ("org_id", world.OrgA), ("project_id", world.ProjectA),
            ("optin_id", optinId), ("call_id", callId), ("hash", "sha256:" + new string('c', 64))));
        crossWrite.SqlState.ShouldBe("42501");

        await using var ownerRead = await TenantScope.BeginAsync(Owner(world));
        (await ownerRead.ScalarAsync<long>(
            "select count(*) from public.cross_border_transfer_evidence where org_id = @org_id", ("org_id", world.OrgA)))
            .ShouldBe(1);
    }
}
