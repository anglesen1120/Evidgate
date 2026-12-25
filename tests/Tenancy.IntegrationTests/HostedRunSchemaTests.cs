using System.Net;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Acceptance row 8: row level security and the composite tenant keys of <c>hosted_egress_origin</c> and
/// <c>hosted_run_request</c> under the application role, and the roles holding <c>hosted_run:create</c>.
/// </summary>
[Trait("Category", "Docker")]
public sealed class HostedRunSchemaTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    : IClassFixture<TenancyHostPool>
{
    [Fact]
    public async Task HostedTables_OtherOrganization_SeesAndWritesNothing_InItsOwnTransaction()
    {
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts);
        var created = await hosted.CreateAsync();
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var otherOrg = Guid.CreateVersion7();
        await hosted.Fixture.ExecuteAsync(
            hosted.Database,
            $"insert into public.organization (id, name, slug) values ('{otherOrg:D}', 'Other', 'o-{otherOrg:N}'::text)");

        await using (var own = await TenantScope.BeginAsync(hosted.Fixture.AppConnectionString(hosted.Database), hosted.Org))
        {
            (await own.ScalarAsync<long>("select count(*) from public.hosted_egress_origin")).ShouldBe(1);
            (await own.ScalarAsync<long>("select count(*) from public.hosted_run_request")).ShouldBe(1);
        }

        await using (var stranger = await TenantScope.BeginAsync(hosted.Fixture.AppConnectionString(hosted.Database), otherOrg))
        {
            (await stranger.ScalarAsync<long>("select count(*) from public.hosted_egress_origin")).ShouldBe(0);
            (await stranger.ScalarAsync<long>("select count(*) from public.hosted_run_request")).ShouldBe(0);
        }

        await using (var writeOrigin = await TenantScope.BeginAsync(hosted.Fixture.AppConnectionString(hosted.Database), otherOrg))
        {
            var refused = await writeOrigin.CaptureErrorAsync(
                "insert into public.hosted_egress_origin (id, org_id, project_id, host, port) values (@id, @org, @project, 'evil.example.com', 443)",
                ("id", Guid.CreateVersion7()), ("org", hosted.Org), ("project", hosted.Project));
            refused.SqlState.ShouldBe("42501");
        }

        await using (var writeRequest = await TenantScope.BeginAsync(hosted.Fixture.AppConnectionString(hosted.Database), otherOrg))
        {
            var refused = await writeRequest.CaptureErrorAsync(
                "insert into public.hosted_run_request (id, org_id, project_id, run_id, script_revision_id, script_id, content_hash, origin_id) "
                + "values (@id, @org, @project, @run, @revision, @script, @hash, @origin)",
                ("id", Guid.CreateVersion7()), ("org", hosted.Org), ("project", hosted.Project),
                ("run", created.Id("run_id")), ("revision", hosted.RevisionId),
                ("script", hosted.Script.Script), ("hash", hosted.Script.Hash), ("origin", hosted.OriginId));
            refused.SqlState.ShouldBe("42501");
        }
    }

    [Fact]
    public async Task HostedRunRequest_AppRoleCannotUpdateOrDelete_AndOwnerUpdateIsRefusedAsImmutable()
    {
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts);
        var created = await hosted.CreateAsync();
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);

        foreach (var statement in new[]
        {
            "update public.hosted_run_request set content_hash = content_hash",
            "delete from public.hosted_run_request",
        })
        {
            await using var app = await TenantScope.BeginAsync(hosted.Fixture.AppConnectionString(hosted.Database), hosted.Org);
            (await app.CaptureErrorAsync(statement)).SqlState.ShouldBe("42501", statement);
        }

        await using var owner = await TenantScope.BeginAsync(hosted.Fixture.OwnerConnectionString(hosted.Database));
        var guarded = await owner.CaptureErrorAsync("update public.hosted_run_request set content_hash = content_hash");
        guarded.SqlState.ShouldBe("23514");
        guarded.MessageText.ShouldStartWith("hosted_run_request_immutable");
    }

    [Fact]
    public async Task HostedRunRequest_ForeignKeysNamingAnotherRunRevisionOrOrigin_AreRefused_AndValidReferencesPass()
    {
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts);
        var created = await hosted.CreateAsync();
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var hostedRun = created.Id("run_id");
        var ordinary = await RunCreationTests.CreateRunAsync(
            hosted.World, RunCreationTests.RunBody(hosted.World.ManifestId));
        ordinary.Status.ShouldBe(HttpStatusCode.Created, ordinary.ErrorMessage);
        var ordinaryRun = ordinary.Id("run_id");

        await using var scope = await TenantScope.BeginAsync(hosted.Fixture.AppConnectionString(hosted.Database), hosted.Org);
        (await scope.ScalarAsync<long>(
            "select count(*) from public.run where org_id = @org and id = @run and project_id = @project",
            ("org", hosted.Org), ("run", ordinaryRun), ("project", hosted.Project))).ShouldBe(1);
        var probes = new (string Run, Guid Revision, Guid Origin, string Constraint)[]
        {
            (Guid.CreateVersion7().ToString(), hosted.RevisionId, hosted.OriginId, "hosted_run_request_run_fk"),
            (ordinaryRun.ToString(), Guid.CreateVersion7(), hosted.OriginId, "hosted_run_request_revision_fk"),
            (ordinaryRun.ToString(), hosted.RevisionId, Guid.CreateVersion7(), "hosted_run_request_origin_fk"),
        };
        foreach (var (run, revision, origin, constraint) in probes)
        {
            await using var probe = await TenantScope.BeginAsync(hosted.Fixture.AppConnectionString(hosted.Database), hosted.Org);
            var error = await probe.CaptureErrorAsync(
                "insert into public.hosted_run_request (id, org_id, project_id, run_id, script_revision_id, script_id, content_hash, origin_id) "
                + "values (@id, @org, @project, @run, @revision, @script, @hash, @origin)",
                ("id", Guid.CreateVersion7()), ("org", hosted.Org), ("project", hosted.Project),
                ("run", Guid.Parse(run)), ("revision", revision),
                ("script", hosted.Script.Script), ("hash", hosted.Script.Hash), ("origin", origin));
            error.SqlState.ShouldBe("23503", constraint);
            error.ConstraintName.ShouldBe(constraint);
        }
    }

    [Fact]
    public async Task HostedRunCreatePermission_IsHeldExactlyByTheThreeRoles()
    {
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts);

        var holders = await hosted.Fixture.ScalarAsync<string>(
            hosted.Database,
            """
            select string_agg(r.code, ',' order by r.code)
              from public.role_permission rp
              join public.role r on r.id = rp.role_id
             where rp.permission_code = 'hosted_run:create' and r.org_id is null
            """);

        holders.ShouldBe("qa_engineer,tenant_admin,test_maintainer");
    }
}
