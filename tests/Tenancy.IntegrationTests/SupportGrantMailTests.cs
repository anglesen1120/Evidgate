using System.Net;
using System.Security.Cryptography;
using System.Text;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Identity.Contracts;
using Evidgate.Modules.Identity.Operators;
using Evidgate.Modules.Notifications.Contracts;
using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Real HTTP, tenant transactions and the database clock: support-grant request, approval and expiry mail reaches
/// active tenant administrators once per event, within the cap, and only through the grant's own outbox row.
/// </summary>
[Collection(ExclusiveTenancySuite.Name)]
[Trait("Category", "Docker")]
public sealed partial class SupportGrantMailTests : IAsyncLifetime
{
    private static readonly string[] RequestScopes = ["project:read"];

    private readonly PostgresTenancyFixture _fixture;
    private DedicatedDatabase? _dedicated;
    private string? _database;

    public SupportGrantMailTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    public async ValueTask InitializeAsync() => _dedicated = await _fixture.CreateDedicatedDatabaseAsync();

    public async ValueTask DisposeAsync()
    {
        if (_dedicated is not null)
        {
            await _dedicated.DisposeAsync();
        }
    }

    private sealed record World(
        TenancyApiFactory Api,
        HttpClient Client,
        CapturingLoggerProvider Logs,
        Guid Org,
        Guid FounderUser,
        Guid FounderMembership,
        string FounderEmail) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Api.DisposeAsync();
        }
    }

    private sealed record Member(Guid UserId, Guid MembershipId, string Email);

    private sealed record NotificationRow(string Key, string Email, string Locale, string Template, string ParamsJson);

    [Fact]
    public async Task RequestMail_GoesOnlyToActiveTenantAdmins_NotDisabledNonAdminOrOtherOrg()
    {
        await using var world = await StartAsync();
        var second = await SeedMemberAsync(world.Org, "tenant_admin", "active", "vi");
        var disabled = await SeedMemberAsync(world.Org, "tenant_admin", "removed");
        var disabledAccount = await SeedMemberAsync(world.Org, "tenant_admin");
        await _fixture.ExecuteAsync(
            _database!,
            $"""update public."user" set status = 'disabled' where id = '{disabledAccount.UserId}';""");
        var nonAdmin = await SeedMemberAsync(world.Org, roleCode: null);
        var otherOrg = await CreateOrgAsync(world.Client, "beta");
        var grant = await SeedGrantAsync(world.Org);

        await InvokeAsync(world, world.Org, grant, SupportGrantNotifications.RequestedKind);

        var rows = await NotificationsAsync(world.Org);
        rows.Select(row => row.Key).ShouldBe(
            [
                $"support_grant:{grant:D}:requested:{world.FounderMembership:D}",
                $"support_grant:{grant:D}:requested:{second.MembershipId:D}",
            ],
            ignoreOrder: true);
        rows.Single(row => row.Key.Contains(second.MembershipId.ToString("D"))).Locale.ShouldBe("vi");
        rows.Single(row => row.Key.Contains(world.FounderMembership.ToString("D"))).Locale.ShouldBe("en");
        rows.ShouldAllBe(row => row.Template == NotificationTemplates.SupportGrantRequested);
        rows.ShouldAllBe(row => row.ParamsJson.Contains("project:read,billing:write", StringComparison.Ordinal));
        rows.Select(row => row.Email).ShouldNotContain(disabled.Email);
        rows.Select(row => row.Email).ShouldNotContain(disabledAccount.Email);
        rows.Select(row => row.Email).ShouldNotContain(nonAdmin.Email);
        (await NotificationsAsync(otherOrg.Org)).ShouldBeEmpty();
        (await NotificationCountAsync(world.Org)).ShouldBe(2);
    }

    [Fact]
    public async Task ApproveMail_SendsOnceAcrossReplayAndTwoParallelApprovals()
    {
        await using var world = await StartAsync();
        var second = await SeedMemberAsync(world.Org, "tenant_admin");
        var grant = await SeedGrantAsync(world.Org);

        var approvals = await Task.WhenAll(
            ApproveAsync(world, world.Org, world.FounderUser, grant, NewKey()),
            ApproveAsync(world, world.Org, world.FounderUser, grant, NewKey()));

        approvals.Count(answer => answer.Status == HttpStatusCode.OK).ShouldBe(1);
        var refused = approvals.Single(answer => answer.Status != HttpStatusCode.OK);
        (refused.Status == HttpStatusCode.Conflict || refused.Status == HttpStatusCode.PreconditionFailed)
            .ShouldBeTrue(refused.ErrorMessage);
        (await ColumnAsync<Guid?>("approved_by", grant)).ShouldBe(world.FounderUser);
        (await OutboxCountAsync(world.Org, grant, SupportGrantNotifications.ApprovedKind)).ShouldBe(1);
        (await OutboxCountAsync(world.Org, grant, SupportGrantNotifications.ExpiredKind)).ShouldBe(1);

        await InvokeAsync(world, world.Org, grant, SupportGrantNotifications.ApprovedKind);
        await InvokeAsync(world, world.Org, grant, SupportGrantNotifications.ApprovedKind);

        var rows = await NotificationsAsync(world.Org);
        rows.Count.ShouldBe(2);
        rows.ShouldAllBe(row => row.Template == NotificationTemplates.SupportGrant);
        rows.Select(row => row.Key).ShouldBe(
            [
                $"support_grant:{grant:D}:approved:{world.FounderMembership:D}",
                $"support_grant:{grant:D}:approved:{second.MembershipId:D}",
            ],
            ignoreOrder: true);
        (await _fixture.ScalarAsync<bool>(
                _database!,
                $"""
                 select bool_and(n.expires_at = g.expires_at)
                   from public.notification n join public.support_grant g on g.id = '{grant}'
                  where n.org_id = '{world.Org}' and n.template = 'support_grant'
                 """))
            .ShouldBeTrue("an approval mail is useful only while the grant itself is");
    }

    [Fact]
    public async Task ApproveRollback_QueuesNoMail()
    {
        await using var world = await StartAsync();
        var grant = await SeedGrantAsync(world.Org);
        await _fixture.ExecuteAsync(
            _database!,
            """
            create or replace function public.test_fail_support_grant_outbox() returns trigger
              language plpgsql as $$
            begin
              if new.task_type = 'identity.support_grant.notify' and new.payload->>'kind' = 'approved' then
                raise exception 'injected outbox failure' using errcode = '23514';
              end if;
              return new;
            end
            $$;
            create trigger test_fail_support_grant_outbox before insert on public.outbox
              for each row execute function public.test_fail_support_grant_outbox();
            """);

        var failed = await ApproveAsync(world, world.Org, world.FounderUser, grant, NewKey());

        failed.Status.ShouldBe(HttpStatusCode.InternalServerError, failed.ErrorMessage);
        (await ColumnAsync<Guid?>("approved_by", grant)).ShouldBeNull();
        (await OutboxCountAsync(world.Org, grant, kind: null)).ShouldBe(0);
        (await NotificationCountAsync(world.Org)).ShouldBe(0);
    }

    [Fact]
    public async Task ExpiryMail_WaitsForTheDeadline_ThenSendsOnce()
    {
        await using var world = await StartAsync();
        var second = await SeedMemberAsync(world.Org, "tenant_admin");
        var grant = await SeedGrantAsync(world.Org, approvedBy: world.FounderUser);

        await Should.ThrowAsync<TaskDeferredException>(() =>
            InvokeAsync(world, world.Org, grant, SupportGrantNotifications.ExpiredKind));
        (await NotificationCountAsync(world.Org)).ShouldBe(0, "nothing is mailed before the grant's own deadline");

        await ExpireAsync(grant);
        await InvokeAsync(world, world.Org, grant, SupportGrantNotifications.ExpiredKind);
        await InvokeAsync(world, world.Org, grant, SupportGrantNotifications.ExpiredKind);

        var rows = await NotificationsAsync(world.Org);
        rows.Count.ShouldBe(2, "a replayed expiry delivery adds no second mail");
        rows.ShouldAllBe(row => row.Template == NotificationTemplates.SupportGrantExpired);
        rows.Select(row => row.Key).ShouldBe(
            [
                $"support_grant:{grant:D}:expired:{world.FounderMembership:D}",
                $"support_grant:{grant:D}:expired:{second.MembershipId:D}",
            ],
            ignoreOrder: true);
        (await _fixture.ScalarAsync<bool>(
                _database!,
                $"select bool_and(expires_at > now() + interval '23 hours') from public.notification where org_id = '{world.Org}'"))
            .ShouldBeTrue("an expiry mail keeps the default lifetime");
    }

    [Fact]
    public async Task RevokedGrant_ReceivesNoRequestedApprovedOrExpiredMail()
    {
        await using var world = await StartAsync();
        var grant = await SeedGrantAsync(world.Org, approvedBy: world.FounderUser);

        var revoked = await world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/support-grants/{grant}/revoke",
            TenancyApiFactory.Caller(org: world.Org, user: world.FounderUser),
            null,
            NewKey());
        revoked.Status.ShouldBe(HttpStatusCode.OK, revoked.ErrorMessage);
        (await OutboxCountAsync(world.Org, grant, kind: null)).ShouldBe(0, "a revoke queues no mail");

        await InvokeAsync(world, world.Org, grant, SupportGrantNotifications.RequestedKind);
        await InvokeAsync(world, world.Org, grant, SupportGrantNotifications.ApprovedKind);
        // Past the deadline, so only the revocation can hold the expiry mail back.
        await ExpireAsync(grant);
        await InvokeAsync(world, world.Org, grant, SupportGrantNotifications.ExpiredKind);

        (await NotificationCountAsync(world.Org)).ShouldBe(0);
    }

    [Fact]
    public async Task FilingReplay_QueuesOneRequestOutboxRowAndOneMailPerAdmin()
    {
        await using var world = await StartAsync();
        var second = await SeedMemberAsync(world.Org, "tenant_admin");
        var project = await SeedProjectAsync(world.Org);
        var (operatorId, tokenHash) = await SeedOperatorAsync();
        var requestKey = "file-" + Guid.NewGuid().ToString("N");

        var filed = await FileSupportGrantAsync(world.Org, project, tokenHash, requestKey);
        var replayed = await FileSupportGrantAsync(world.Org, project, tokenHash, requestKey);

        filed.Outcome.ShouldBe("filed");
        replayed.Outcome.ShouldBe("replayed");
        replayed.GrantId.ShouldBe(filed.GrantId);
        (await OutboxCountAsync(world.Org, filed.GrantId, SupportGrantNotifications.RequestedKind)).ShouldBe(1);
        (await _fixture.ScalarAsync<long>(
                _database!,
                $"select count(*) from public.support_grant where org_id = '{world.Org}'"))
            .ShouldBe(1);

        await InvokeAsync(world, world.Org, filed.GrantId, SupportGrantNotifications.RequestedKind);
        await InvokeAsync(world, world.Org, filed.GrantId, SupportGrantNotifications.RequestedKind);

        var rows = await NotificationsAsync(world.Org);
        rows.Select(row => row.Key).ShouldBe(
            [
                $"support_grant:{filed.GrantId:D}:requested:{world.FounderMembership:D}",
                $"support_grant:{filed.GrantId:D}:requested:{second.MembershipId:D}",
            ],
            ignoreOrder: true);
        rows.ShouldAllBe(row => row.Template == NotificationTemplates.SupportGrantRequested);
        rows.Select(row => row.ParamsJson).ShouldAllBe(json => json.Contains("project:read", StringComparison.Ordinal));
        (await _fixture.ScalarAsync<Guid>(
                _database!,
                $"select operator_user_id from public.support_grant where id = '{filed.GrantId}'"))
            .ShouldBe(operatorId);
    }

    [Fact]
    public async Task RecipientCap_ReturnsOldestTwenty_AndLogsOnlyTheOmittedCount()
    {
        await using var world = await StartAsync();
        var expected = new List<Member>();
        var omittedNewest = await SeedMemberAsync(world.Org, "tenant_admin", createdAtSql: "now() - interval '10 minutes'");
        for (var i = 0; i < 20; i++)
        {
            var member = await SeedMemberAsync(
                world.Org,
                "tenant_admin",
                locale: i == 1 ? "vi" : null,
                createdAtSql: $"now() - interval '{30 - i} minutes'");
            expected.Add(member);
        }

        var listed = await ListRecipientsAsync(world, world.Org);

        listed.OrganizationName.ShouldBe("acme");
        listed.Recipients.Count.ShouldBe(ITenantAdminMailRecipients.MaxRecipients);
        listed.Recipients.Select(recipient => recipient.MembershipId).ShouldBe(expected.Select(member => member.MembershipId));
        listed.Recipients.Select(recipient => recipient.Email).ShouldBe(expected.Select(member => member.Email));
        listed.Recipients[1].Locale.ShouldBe("vi");
        listed.Recipients[0].Locale.ShouldBe("en");
        listed.Recipients.ShouldNotContain(recipient => recipient.MembershipId == omittedNewest.MembershipId);
        listed.Recipients.ShouldNotContain(recipient => recipient.MembershipId == world.FounderMembership);

        var grant = await SeedGrantAsync(world.Org);
        await InvokeAsync(world, world.Org, grant, SupportGrantNotifications.RequestedKind);
        var rows = await NotificationsAsync(world.Org);
        rows.Count.ShouldBe(ITenantAdminMailRecipients.MaxRecipients);
        rows.Select(row => row.Email).ShouldNotContain(omittedNewest.Email);
        rows.Select(row => row.Email).ShouldNotContain(world.FounderEmail);

        var logs = world.Logs.Entries
            .Where(entry => entry.Category.EndsWith("TenantAdminMailRecipients", StringComparison.Ordinal)
                || entry.Category.EndsWith("SupportGrantNotifyTaskHandler", StringComparison.Ordinal))
            .ToArray();
        logs.ShouldNotBeEmpty("the omitted recipient count must be observable");
        logs.Any(entry => entry.Message.Contains("omitted: 2", StringComparison.Ordinal)).ShouldBeTrue();
        var texts = logs.SelectMany(entry => entry.Texts).ToArray();
        foreach (var text in texts)
        {
            text.ShouldNotContain("@");
            text.ShouldNotContain(grant.ToString("D"));
            text.ShouldNotContain(omittedNewest.UserId.ToString("D"));
            text.ShouldNotContain(expected[0].UserId.ToString("D"));
        }
    }

    // ------------------------------------------------------------------ helpers

    private async Task<World> StartAsync()
    {
        _database = _dedicated!.Name;
        var logs = new CapturingLoggerProvider();
        var api = TenancyApiFactory.GrantAll(
            _fixture.AppConnectionString(_database),
            services => services.AddLogging(builder => builder.AddProvider(logs)));
        var client = api.CreateClient();
        var founder = await CreateOrgAsync(client, "acme");

        return new World(api, client, logs, founder.Org, founder.UserId, founder.MembershipId, founder.Email);
    }

    private async Task<(Guid Org, Guid UserId, Guid MembershipId, string Email)> CreateOrgAsync(
        HttpClient client, string name)
    {
        var founder = Guid.CreateVersion7();
        var email = $"founder-{founder:N}@example.test";
        var slug = $"{name}-{founder:N}"[..30];
        var created = await client.SendAsync(
            HttpMethod.Post,
            "/v1/orgs",
            TenancyApiFactory.Caller(user: founder, email: email),
            new { name, slug },
            NewKey());
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var org = created.Body.GetProperty("id").GetGuid();
        var membership = await _fixture.ScalarAsync<Guid>(
            _database!,
            $"select id from public.membership where org_id = '{org}' and user_id = '{founder}'");

        return (org, founder, membership, email);
    }

    private async Task<Member> SeedMemberAsync(
        Guid org,
        string? roleCode = null,
        string status = "active",
        string? locale = null,
        string? createdAtSql = null)
    {
        var user = Guid.CreateVersion7();
        var membership = Guid.CreateVersion7();
        var email = $"member-{user:N}@example.test";
        var localeSql = locale is null ? "null" : $"'{locale}'";
        await _fixture.ExecuteAsync(
            _database!,
            $"""
             insert into public."user" (id, email, preferred_locale) values ('{user}', '{email}', {localeSql});
             insert into public.membership (id, org_id, user_id, invited_email, status, created_at)
             values ('{membership}', '{org}', '{user}', '{email}', '{status}', {createdAtSql ?? "now()"});
             """);
        if (roleCode is not null)
        {
            await _fixture.ExecuteAsync(
                _database!,
                $"""
                 insert into public.membership_role (id, org_id, membership_id, role_id)
                 select gen_random_uuid(), '{org}', '{membership}', r.id
                   from public.role r where r.code = '{roleCode}' and r.org_id is null;
                 """);
            (await _fixture.ScalarAsync<long>(
                    _database!,
                    $"""
                     select count(*) from public.membership_role mr join public.role r on r.id = mr.role_id
                      where mr.membership_id = '{membership}' and r.code = '{roleCode}'
                     """))
                .ShouldBe(1);
        }

        return new Member(user, membership, email);
    }

    private async Task<Guid> SeedGrantAsync(Guid org, Guid? approvedBy = null)
    {
        var grant = Guid.CreateVersion7();
        var op = Guid.CreateVersion7();
        await _fixture.ExecuteAsync(
            _database!,
            $"""
             insert into public.platform_operator (id, issuer, subject)
             values ('{op}', 'https://accounts.google.com', 'op-{op:N}');
             insert into public.support_grant
               (id, org_id, operator_user_id, scopes, project_ids, reason, created_at, expires_at)
             values ('{grant}', '{org}', '{op}', array['project:read', 'billing:write'], ARRAY[]::uuid[],
                     'support test', now() - interval '4 hours', now() + interval '2 hours');
             """);
        if (approvedBy is not null)
        {
            // The guard files every grant as requested, so approval is a second statement.
            await _fixture.ExecuteAsync(
                _database!,
                $"update public.support_grant set approved_by = '{approvedBy.Value}', approved_at = now() where id = '{grant}';");
        }

        return grant;
    }

    /// <summary>Moves the deadline into the past; the guard makes it immutable, so it is off for this statement.</summary>
    private Task ExpireAsync(Guid grant) => _fixture.ExecuteAsync(
        _database!,
        $"""
         alter table public.support_grant disable trigger support_grant_guard;
         update public.support_grant set expires_at = now() - interval '1 minute' where id = '{grant}';
         alter table public.support_grant enable trigger support_grant_guard;
         """);

    private async Task<Guid> SeedProjectAsync(Guid org)
    {
        var project = Guid.CreateVersion7();
        await _fixture.ExecuteAsync(
            _database!,
            $"insert into public.project (id, org_id, name, slug) values ('{project}', '{org}', 'pp', 'pp-{project:N}');");
        return project;
    }

    private async Task<(Guid OperatorId, byte[] TokenHash)> SeedOperatorAsync()
    {
        var op = Guid.CreateVersion7();
        var hash = RandomNumberGenerator.GetBytes(32);
        await _fixture.ExecuteAsync(
            _database!,
            $"""
             insert into public.platform_operator (id, issuer, subject)
             values ('{op}', 'https://accounts.google.com', 'op-{op:N}');
             insert into public.platform_operator_session
               (operator_id, token_hash, idle_expires_at, absolute_expires_at)
             values ('{op}', decode('{Convert.ToHexString(hash)}', 'hex'),
                     now() + interval '30 minutes', now() + interval '8 hours');
             """);
        return (op, hash);
    }

    private async Task<(string Outcome, Guid GrantId)> FileSupportGrantAsync(
        Guid org, Guid project, byte[] tokenHash, string requestKey)
    {
        await using var connection = new NpgsqlConnection(_fixture.OwnerConnectionString(_database!));
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            select outcome, grant_id
              from evidgate.support_grant_file(
                   @hashes, @org_id, @scopes, @project_ids, @reason, @expires_at,
                   @key, @hash, @request_id, @trace_id)
            """;
        command.Parameters.Add(new NpgsqlParameter("hashes", NpgsqlDbType.Array | NpgsqlDbType.Bytea)
        {
            Value = new[] { tokenHash },
        });
        command.Parameters.Add(new NpgsqlParameter("org_id", NpgsqlDbType.Uuid) { Value = org });
        command.Parameters.Add(new NpgsqlParameter("scopes", NpgsqlDbType.Array | NpgsqlDbType.Text)
        {
            Value = RequestScopes,
        });
        command.Parameters.Add(new NpgsqlParameter("project_ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid)
        {
            Value = new[] { project },
        });
        command.Parameters.AddWithValue("reason", "session check");
        command.Parameters.Add(new NpgsqlParameter("expires_at", NpgsqlDbType.TimestampTz)
        {
            Value = DateTimeOffset.UtcNow.AddHours(1),
        });
        command.Parameters.AddWithValue("key", requestKey);
        command.Parameters.Add(new NpgsqlParameter("hash", NpgsqlDbType.Bytea)
        {
            Value = SHA256.HashData(Encoding.UTF8.GetBytes(requestKey)),
        });
        command.Parameters.AddWithValue("request_id", "req-" + Guid.NewGuid().ToString("N"));
        command.Parameters.AddWithValue("trace_id", "trace-" + Guid.NewGuid().ToString("N"));
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        (await reader.ReadAsync(TestContext.Current.CancellationToken)).ShouldBeTrue();
        return (reader.GetString(0), reader.GetGuid(1));
    }

    private static Task<ApiAnswer> ApproveAsync(World world, Guid org, Guid user, Guid grant, string key) =>
        world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/support-grants/{grant}/approve",
            TenancyApiFactory.Caller(org: org, user: user),
            null,
            key);

    private static async Task InvokeAsync(World world, Guid org, Guid grant, string kind)
    {
        var invoker = world.Api.Services.GetServices<ITaskHandlerInvoker>()
            .Single(invoker => invoker.TaskType == SupportGrantNotifications.TaskType);
        await using var services = world.Api.Services.CreateAsyncScope();
        var factory = services.ServiceProvider.GetRequiredService<ITenantScopeFactory>();
        await using var scope = await factory.BeginAsync(
            org, null, false, TestContext.Current.CancellationToken);
        await invoker.InvokeAsync(
            SupportGrantNotifications.Payload(grant, kind), scope, TestContext.Current.CancellationToken);
        await scope.CommitAsync(TestContext.Current.CancellationToken);
    }

}
