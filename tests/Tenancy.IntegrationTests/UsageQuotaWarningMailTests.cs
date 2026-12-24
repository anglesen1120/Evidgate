// A quota warning task becomes one mail request per tenant administrator: two counters and a replayed task
// still write one row per administrator, metric and month; a new month mails again; a task from a past month
// mails nothing; a plan ceiling sets the percentage the mail prints; an opted-out organization gets no send.
using System.Globalization;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Notifications.Contracts;
using Evidgate.Modules.Notifications.Delivery;
using Evidgate.Modules.Usage.Application.Quota;
using Evidgate.Modules.Usage.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The warning mail: <see cref="QuotaWarningNotifyHandler"/> turns a <c>usage.quota.warn</c> task into one
/// <c>quota_warning</c> request per tenant administrator, and the send path honours the organization's opt-out.
/// </summary>
[Trait("Category", "Docker")]
public sealed class UsageQuotaWarningMailTests
{
    private readonly PostgresTenancyFixture _fixture;

    public UsageQuotaWarningMailTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task TwoCountersReplayed_MailEachAdminOnce()
    {
        await using var host = await MailHost.StartAsync(_fixture);
        var month = await host.CurrentMonthAsync();
        var founderId = await host.FounderMembershipIdAsync();
        var secondId = await host.AddAdminAsync("second-admin@example.test");
        await host.SeedCounterAsync(project: null, used: 0m, limit: 10m, month);
        await host.SeedCounterAsync(project: host.Project, used: 0m, limit: 10m, month);

        var warned = await host.CheckAsync(host.OrgRequest(8m));
        warned.Decision.ShouldBe(QuotaDecision.Warn);

        var payloads = await host.WarnPayloadsAsync();
        payloads.Count.ShouldBe(2, "the organization and the project counters each crossed their warning line");

        foreach (var payload in payloads)
        {
            await host.RunWarningAsync(host.Org, payload);
            await host.RunWarningAsync(host.Org, payload);
        }

        var rows = await host.NotificationsAsync(host.Org);
        rows.Count.ShouldBe(2, "one row per administrator, however many counters and replays asked");
        rows.Select(row => row.Key).OrderBy(key => key, StringComparer.Ordinal).ShouldBe(
            new[]
            {
                $"quota_warning:results:{month}:{founderId:D}",
                $"quota_warning:results:{month}:{secondId:D}",
            }.OrderBy(key => key, StringComparer.Ordinal).ToArray());

        foreach (var row in rows)
        {
            row.Template.ShouldBe(NotificationTemplates.QuotaWarning);
            var parameters = row.Parameters();
            parameters.GetProperty(NotificationParameters.OrganizationName).GetString().ShouldBe(host.Slug);
            parameters.GetProperty(NotificationParameters.Metric).GetString().ShouldBe("results");
            parameters.GetProperty(NotificationParameters.UsedPercent).GetString().ShouldBe("80");
            parameters.GetProperty(NotificationParameters.Period).GetString().ShouldBe(month);
        }
    }

    [Fact]
    public async Task PreviousPeriodRow_DoesNotStopCurrentMonthMail()
    {
        await using var host = await MailHost.StartAsync(_fixture);
        var month = await host.CurrentMonthAsync();
        var previous = await host.PreviousMonthAsync();
        var founderId = await host.FounderMembershipIdAsync();
        await host.SeedSentNotificationAsync(
            host.Org,
            $"quota_warning:results:{previous}:{founderId:D}",
            "founder@example.test",
            previous);

        await host.RunWarningAsync(host.Org, MailHost.Payload(month));

        var rows = await host.NotificationsAsync(host.Org);
        rows.Select(row => row.Key).ShouldContain($"quota_warning:results:{month}:{founderId:D}");
        rows.Count.ShouldBe(2, "the previous month's row is a different key and the current month mails again");
    }

    [Fact]
    public async Task PastPeriodTask_MailsNothing()
    {
        await using var host = await MailHost.StartAsync(_fixture);
        var previous = await host.PreviousMonthAsync();

        await host.RunWarningAsync(host.Org, MailHost.Payload(previous));

        (await host.NotificationsAsync(host.Org)).ShouldBeEmpty();
    }

    [Fact]
    public async Task QuotaWarningPreferenceOff_NoProviderCall()
    {
        await using var host = await MailHost.StartAsync(_fixture);
        var month = await host.CurrentMonthAsync();
        await host.SetQuotaWarningPreferenceAsync(host.Org, enabled: false);

        await host.RunWarningAsync(host.Org, MailHost.Payload(month));

        var pending = (await host.NotificationsAsync(host.Org)).ShouldHaveSingleItem();
        pending.Template.ShouldBe(NotificationTemplates.QuotaWarning);
        pending.State.ShouldBe("pending");

        await host.RunSendAsync(host.Org, pending.Id);

        var suppressed = (await host.NotificationsAsync(host.Org)).ShouldHaveSingleItem();
        suppressed.State.ShouldBe("suppressed");
        suppressed.LastErrorCode.ShouldBe("category_opted_out");
        host.Sender.Sends.ShouldBeEmpty("an opted-out organization never reaches the provider");
    }

    [Fact]
    public async Task PlanCeilingLowerThanCounterLimit_PercentAgainstCeiling()
    {
        await using var host = await MailHost.StartAsync(_fixture);
        var month = await host.CurrentMonthAsync();
        await host.AssignPlanAsync(resultsLimit: 50);
        await host.SeedCounterAsync(project: null, used: 39m, limit: 1000m, month);

        var warned = await host.CheckAsync(host.OrgRequest(1m));
        warned.Decision.ShouldBe(QuotaDecision.Warn, "the plan ceiling of 50 is the effective limit, not the 1000 cap");

        var payload = (await host.WarnPayloadsAsync()).ShouldHaveSingleItem();
        payload.QuotaLimit.ShouldBe(50m, "the warning carries the effective limit, least of cap and plan ceiling");
        payload.Used.ShouldBe(40m);
        payload.ProjectId.ShouldBeNull();
        payload.Period.ShouldBe(month);

        await host.RunWarningAsync(host.Org, payload);

        var row = (await host.NotificationsAsync(host.Org)).ShouldHaveSingleItem();
        row.Parameters().GetProperty(NotificationParameters.UsedPercent).GetString().ShouldBe("80");
    }

    [Fact]
    public async Task OtherOrg_Untouched()
    {
        await using var host = await MailHost.StartAsync(_fixture);
        var month = await host.CurrentMonthAsync();
        var other = await host.AddOtherOrgAsync();

        await host.RunWarningAsync(host.Org, MailHost.Payload(month));

        (await host.NotificationsAsync(host.Org)).ShouldNotBeEmpty();
        (await host.NotificationsAsync(other)).ShouldBeEmpty();
    }

    private static readonly JsonSerializerOptions PayloadJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
    };

    private sealed class MailHost : IAsyncDisposable
    {
        private readonly HttpClient _client;
        private readonly PostgresTenancyFixture _fixture;

        private MailHost(
            PostgresTenancyFixture fixture,
            TenancyApiFactory api,
            HttpClient client,
            string database,
            Guid org,
            Guid project,
            string slug,
            SpyEmailSender sender)
        {
            _fixture = fixture;
            Api = api;
            _client = client;
            Database = database;
            Org = org;
            Project = project;
            Slug = slug;
            Sender = sender;
        }

        internal TenancyApiFactory Api { get; }

        internal string Database { get; }

        internal Guid Org { get; }

        internal Guid Project { get; }

        internal string Slug { get; }

        internal SpyEmailSender Sender { get; }

        internal static async Task<MailHost> StartAsync(PostgresTenancyFixture fixture)
        {
            var database = await fixture.SharedDatabaseAsync();
            var sender = new SpyEmailSender();
            var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["EVIDGATE:Login:PublicBaseUrl"] = "https://app.evidgate.test",
                ["EVIDGATE:Notifications:EmailEnabled"] = "true",
                ["EVIDGATE:Notifications:From"] = "Evidgate <no-reply@evidgate.test>",
                ["EVIDGATE:Notifications:SuppressionPepper"] = Convert.ToBase64String(new byte[32]),
            };
            var api = TenancyApiFactory.RealResolver(fixture.AppConnectionString(database), settings, services =>
            {
                services.RemoveAll<IEmailSender>();
                services.AddSingleton<IEmailSender>(sender);
            });
            var client = api.CreateClient();
            client.BaseAddress = new Uri(UsageQuotaWorld.OperatorOrigin);
            var slug = Unique.Slug("warnmail");
            var user = Guid.CreateVersion7();
            var org = await CreateOrgAsync(client, user, slug);
            var project = await CreateProjectAsync(client, user, org, Unique.Slug("meter"));

            return new MailHost(fixture, api, client, database, org, project, slug, sender);
        }

        internal QuotaCheckRequest OrgRequest(decimal quantity) =>
            new(UsageMetric.Results, null, Project, quantity, IncludeTenantScope: true);

        internal static QuotaWarningPayload Payload(string period) =>
            new(Guid.CreateVersion7(), null, period, "results", 8m, 10m, 0.8m);

        internal async Task<string> CurrentMonthAsync() =>
            await _fixture.ScalarAsync<string>(
                Database, "select to_char(now() at time zone 'UTC','YYYY-MM')");

        internal async Task<string> PreviousMonthAsync() =>
            await _fixture.ScalarAsync<string>(
                Database,
                "select to_char((date_trunc('month', now() at time zone 'UTC') - interval '1 month')::date,'YYYY-MM')");

        internal async Task<Guid> FounderMembershipIdAsync() =>
            await _fixture.ScalarAsync<Guid>(
                Database,
                $"""
                select m.id
                  from public.membership m
                 where m.org_id = '{Org:D}' and m.status = 'active'
                 order by m.created_at, m.id
                 limit 1
                """);

        internal async Task<Guid> AddAdminAsync(string email)
        {
            var id = Guid.CreateVersion7();
            await _fixture.ExecuteAsync(
                Database,
                $"""
                insert into public.membership (id, org_id, invited_email, status)
                values ('{id:D}', '{Org:D}', '{email}', 'active');
                insert into public.membership_role (id, org_id, membership_id, role_id)
                select gen_random_uuid(), '{Org:D}', '{id:D}', r.id
                  from public.role r where r.code = 'tenant_admin' and r.org_id is null;
                """);
            return id;
        }

        internal async Task<Guid> AddOtherOrgAsync()
        {
            var founder = Guid.CreateVersion7();
            var otherOrg = await CreateOrgAsync(_client, founder, Unique.Slug("warnother"));
            await CreateProjectAsync(_client, founder, otherOrg, Unique.Slug("other"));
            return otherOrg;
        }

        internal Task SeedCounterAsync(Guid? project, decimal used, decimal limit, string month) =>
            _fixture.ExecuteAsync(
                Database,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"""
                    insert into public.quota_counter (id, org_id, project_id, period, metric, used, quota_limit, warn_ratio)
                    values ('{Guid.CreateVersion7():D}', '{Org:D}',
                            {(project is { } p ? $"'{p:D}'" : "null")}, '{month}', 'results', {used}, {limit}, 0.8);
                    """));

        internal Task AssignPlanAsync(long resultsLimit)
        {
            var revision = Guid.CreateVersion7();
            var code = $"seed-{revision:N}";
            return _fixture.ExecuteAsync(
                Database,
                $"""
                set session_replication_role = replica;
                insert into public.usage_plan_revision
                  (id, code, seq, label, results_limit, ai_credit_limit_micro, actor_id)
                values ('{revision:D}', '{code}', 1, 'seeded', {resultsLimit}, 1000, uuidv7());
                insert into public.usage_plan_assignment
                  (id, org_id, seq, plan_revision_id, results_limit, ai_credit_limit_micro, grant_id, operator_id,
                   request_key, request_hash)
                select uuidv7(), '{Org:D}', coalesce(max(a.seq), 0) + 1, '{revision:D}', {resultsLimit}, 1000,
                       uuidv7(), uuidv7(), '{code}', decode(repeat('00', 32), 'hex')
                  from public.usage_plan_assignment a where a.org_id = '{Org:D}';
                set session_replication_role = origin;
                """);
        }

        internal async Task<QuotaCheckResult> CheckAsync(QuotaCheckRequest request)
        {
            var token = TestContext.Current.CancellationToken;
            await using var services = Api.Services.CreateAsyncScope();
            var provider = services.ServiceProvider;
            var scopes = provider.GetRequiredService<ITenantScopeFactory>();
            await using var scope = await scopes.BeginAsync(Org, null, false, token);
            var result = await provider.GetRequiredService<IQuotaGate>().CheckAsync(request, token);
            await scope.CommitAsync(token);
            return result;
        }

        internal async Task<IReadOnlyList<QuotaWarningPayload>> WarnPayloadsAsync()
        {
            await using var connection = await _fixture.OpenSuperuserAsync(Database);
            await using var command = connection.CreateCommand();
            command.CommandText =
                """
                select payload::text
                  from public.outbox
                 where org_id = @org and task_type = @task
                 order by created_at, id
                """;
            command.Parameters.AddWithValue("org", Org);
            command.Parameters.AddWithValue("task", QuotaWarningTask.TaskType);
            var payloads = new List<QuotaWarningPayload>();
            await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
            while (await reader.ReadAsync(TestContext.Current.CancellationToken))
            {
                payloads.Add(JsonSerializer.Deserialize<QuotaWarningPayload>(reader.GetString(0), PayloadJson)!);
            }

            return payloads;
        }

        internal async Task RunWarningAsync(Guid org, QuotaWarningPayload payload)
        {
            var token = TestContext.Current.CancellationToken;
            var invoker = new TaskHandlerAdapter<QuotaWarningPayload>(
                Api.Services.GetRequiredService<QuotaWarningNotifyHandler>());
            var scopes = Api.Services.GetRequiredService<ITenantScopeFactory>();
            await using var scope = await scopes.BeginAsync(org, null, false, token);
            await invoker.InvokeAsync(QuotaWarningTask.PayloadJson(payload), scope, token);
            await scope.CommitAsync(token);
        }

        internal async Task RunSendAsync(Guid org, Guid notificationId)
        {
            var token = TestContext.Current.CancellationToken;
            var invoker = new TransactionlessTaskHandlerAdapter<NotificationSendPayload>(
                Api.Services.GetRequiredService<NotificationSendHandler>());
            var payload = JsonSerializer.Serialize(new Dictionary<string, object?> { ["notification_id"] = notificationId });
            await invoker.InvokeWithoutScopeAsync(payload, org, token);
        }

        internal async Task<IReadOnlyList<NotificationRow>> NotificationsAsync(Guid org)
        {
            await using var connection = await _fixture.OpenSuperuserAsync(Database);
            await using var command = connection.CreateCommand();
            command.CommandText =
                """
                select id, notification_key, template, recipient_email, params::text, locale, state, last_error_code
                  from public.notification
                 where org_id = @org
                 order by notification_key
                """;
            command.Parameters.AddWithValue("org", org);
            var rows = new List<NotificationRow>();
            await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
            while (await reader.ReadAsync(TestContext.Current.CancellationToken))
            {
                rows.Add(new NotificationRow(
                    reader.GetGuid(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetString(5),
                    reader.GetString(6),
                    await reader.IsDBNullAsync(7, TestContext.Current.CancellationToken)
                        ? null
                        : reader.GetString(7)));
            }

            return rows;
        }

        internal Task SeedSentNotificationAsync(Guid org, string key, string recipient, string month) =>
            _fixture.ExecuteAsync(
                Database,
                $"""
                insert into public.notification
                  (id, org_id, notification_key, template, locale, recipient_email, params, state, expires_at, sent_at)
                values
                  ('{Guid.CreateVersion7():D}', '{org:D}', '{key}', 'quota_warning', 'en', '{recipient}',
                   jsonb_build_object('organization_name', '{Slug}', 'metric', 'results',
                                      'used_percent', '80', 'period', '{month}'),
                   'sent', now() + interval '1 day', now());
                """);

        internal Task SetQuotaWarningPreferenceAsync(Guid org, bool enabled) =>
            _fixture.ExecuteAsync(
                Database,
                $"""
                insert into public.notification_preference (org_id, category, enabled)
                values ('{org:D}', 'quota_warning', {(enabled ? "true" : "false")});
                """);

        public async ValueTask DisposeAsync()
        {
            _client.Dispose();
            await Api.DisposeAsync();
        }
    }

    private sealed record NotificationRow(
        Guid Id,
        string Key,
        string Template,
        string Recipient,
        string ParamsJson,
        string Locale,
        string State,
        string? LastErrorCode)
    {
        internal JsonElement Parameters()
        {
            using var document = JsonDocument.Parse(ParamsJson);
            return document.RootElement.Clone();
        }
    }
}
