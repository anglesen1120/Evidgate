using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Usage.Contracts;
using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shouldly;
using Xunit;
using static Identity.IntegrationTests.Operators.Http.OperatorHttpSupportHelpers;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>One answer of a plan route: the status, the raw body and the ETag.</summary>
internal sealed record PlanAnswer(HttpStatusCode Status, string Body, string? ETag)
{
    internal JsonElement Json
    {
        get
        {
            using var document = JsonDocument.Parse(Body);
            return document.RootElement.Clone();
        }
    }

    internal string? ErrorCode =>
        Body.Length > 0 && Json.TryGetProperty("error", out var error) ? error.GetProperty("code").GetString() : null;

    internal Guid Id => Json.GetProperty("id").GetGuid();
}

/// <summary>
/// An organization with a project, its tenant admin, a signed-in operator and an approved support grant naming
/// <c>billing:write</c>, all made through the real routes.
/// </summary>
internal sealed class PlanTestWorld : IDisposable
{
    internal const string NoRevision = "\"00000000-0000-0000-0000-000000000000\"";

    private const string Plans = "/internal/operator/plans";

    private readonly bool _ownsHost;

    private PlanTestWorld(
        OperatorHttpTestHost host, bool ownsHost, HttpClient tenant, HttpClient client, SignedInOperator signed,
        string subject, Guid operatorId)
    {
        Host = host;
        _ownsHost = ownsHost;
        Tenant = tenant;
        Client = client;
        Signed = signed;
        Subject = subject;
        OperatorId = operatorId;
    }

    internal OperatorHttpTestHost Host { get; }

    internal HttpClient Tenant { get; }

    internal HttpClient Client { get; }

    internal SignedInOperator Signed { get; }

    internal string Subject { get; }

    internal Guid OperatorId { get; }

    internal Guid Org { get; private set; }

    internal Guid Project { get; private set; }

    internal TenantSession Admin { get; private set; } = null!;

    internal Guid GrantId { get; private set; }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static async Task<PlanTestWorld> CreateAsync(
        DatabaseFixture fixture, string? scope = "billing:write", bool withDataConnection = true)
    {
        var world = await OperatorOnlyAsync(CreateHost(fixture, withDataConnection), ownsHost: true);
        await world.AddOrganizationAsync(scope);
        return world;
    }

    private static async Task<PlanTestWorld> OperatorOnlyAsync(OperatorHttpTestHost host, bool ownsHost)
    {
        var subject = "op-plan-" + Guid.CreateVersion7().ToString("N");
        var (client, signed) = await SignInOperatorAsync(host, subject);
        return new PlanTestWorld(
            host, ownsHost, host.CreateTenantClient(), client, signed, subject, await host.OperatorIdAsync(subject));
    }

    private async Task AddOrganizationAsync(string? scope)
    {
        Org = await SeedOrgAsync(Host, "plan");
        Project = await SeedProjectAsync(Host, Org, "plan-project");
        Admin = await Host.SignInMemberAsync(Tenant, Org, Project);
        if (scope is not null)
        {
            GrantId = await ApprovedGrantAsync(Org, Project, Admin, scope);
        }
    }

    internal async Task<Guid> ApprovedGrantAsync(Guid org, Guid project, TenantSession admin, string scope)
    {
        var filed = await FileAsync(Client, Signed, org, [project], scope: scope);
        filed.Status.ShouldBe(HttpStatusCode.Created, filed.Body);
        using var approved = await ApproveAsync(Tenant, admin, filed.GrantId!.Value);
        approved.StatusCode.ShouldBe(HttpStatusCode.OK, await approved.Content.ReadAsStringAsync(Token));
        return filed.GrantId!.Value;
    }

    internal static string NewCode() => "plan-" + Guid.CreateVersion7().ToString("N")[^10..];

    internal static string Terms(long results, long aiCreditMicro = 0) => string.Create(
        CultureInfo.InvariantCulture,
        $$"""
        {"label":"Pilot","limits":[
          {"metric":"results","unit":"result","period":"month","limit":{{results}}},
          {"metric":"ai_credit","unit":"micro_credit","period":"month","limit":{{aiCreditMicro}}}]}
        """);

    internal static string AssignmentPath(Guid org) => $"/internal/operator/orgs/{org:D}/plan-assignment";

    internal async Task<PlanAnswer> SendAsync(
        HttpMethod method, string path, string? body = null, string? ifMatch = null, string? key = null,
        HttpClient? client = null, string? cookie = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add("Cookie", cookie ?? Signed.CookieHeader);
        if (method != HttpMethod.Get)
        {
            request.Headers.Add("Origin", OperatorHttpTestHost.Origin);
            request.Headers.Add("X-XSRF-TOKEN", Signed.XsrfToken);
        }

        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        if (key is not null)
        {
            request.Headers.Add("Idempotency-Key", key);
        }

        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        using var response = await (client ?? Client).SendAsync(request, Token);
        return new PlanAnswer(
            response.StatusCode,
            await response.Content.ReadAsStringAsync(Token),
            response.Headers.ETag?.Tag);
    }

    internal Task<PlanAnswer> PublishAsync(string code, string body, string ifMatch = NoRevision) =>
        SendAsync(HttpMethod.Put, $"{Plans}/{code}", body, ifMatch);

    /// <summary>Publishes a new plan and answers its revision id.</summary>
    internal async Task<Guid> PlanAsync(long results, long aiCreditMicro = 0)
    {
        var answer = await PublishAsync(NewCode(), Terms(results, aiCreditMicro));
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        return answer.Id;
    }

    internal Task<PlanAnswer> AssignAsync(
        Guid revision, string ifMatch = NoRevision, string? key = null, Guid? org = null) =>
        SendAsync(
            HttpMethod.Put,
            AssignmentPath(org ?? Org),
            $$"""{"plan_revision_id":"{{revision:D}}"}""",
            ifMatch,
            key ?? Guid.CreateVersion7().ToString("D"));

    /// <summary>Assigns and answers the new assignment's ETag.</summary>
    internal async Task<string> AssignedAsync(Guid revision, string ifMatch = NoRevision)
    {
        var answer = await AssignAsync(revision, ifMatch);
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body);
        return answer.ETag!;
    }

    internal Task<PlanAnswer> ViewAsync() => SendAsync(HttpMethod.Get, AssignmentPath(Org));

    /// <summary>One gate question in a tenant transaction of its own, committed.</summary>
    internal async Task<QuotaCheckResult> AdmitAsync(decimal quantity, Guid? org = null, Guid? project = null, string? period = null)
    {
        await using var services = Host.Services.CreateAsyncScope();
        await using var scope = await services.ServiceProvider.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(org ?? Org, null, false, Token);
        var result = await services.ServiceProvider.GetRequiredService<IQuotaGate>()
            .CheckAsync(Question(quantity, project ?? Project, period), Token);
        await scope.CommitAsync(Token);
        return result;
    }

    /// <summary>The room left this month: the largest quantity the advisory read would not refuse.</summary>
    internal async Task ShouldHaveHeadroomAsync(decimal headroom)
    {
        await using var services = Host.Services.CreateAsyncScope();
        await using var scope = await services.ServiceProvider.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(Org, null, false, Token);
        var gate = services.ServiceProvider.GetRequiredService<IQuotaGate>();
        if (headroom > 0)
        {
            (await gate.PeekAsync(Question(headroom, Project, null), Token)).Blocked
                .ShouldBeFalse($"{headroom} units must still fit");
        }

        (await gate.PeekAsync(Question(headroom + 1, Project, null), Token)).Blocked
            .ShouldBeTrue($"{headroom + 1} units must not fit");
    }

    internal static QuotaCheckRequest Question(decimal quantity, Guid project, string? period) =>
        new(UsageMetric.Results, period, project, quantity, IncludeTenantScope: true);

    internal Task SqlAsync(string sql, params (string Name, object Value)[] parameters) =>
        Host.ExecuteSuperuserSqlAsync(sql, parameters);

    internal async Task<T> ScalarAsync<T>(string sql, params (string Name, object Value)[] parameters)
    {
        var database = new NpgsqlConnectionStringBuilder(Host.Fixture.OwnerConnectionString).Database!;
        await using var connection = await Host.Fixture.OpenSuperuserAsync(database, Token);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (T)(await command.ExecuteScalarAsync(Token))!;
    }

    internal Task<long> AssignmentCountAsync(Guid? org = null) => ScalarAsync<long>(
        "select count(*) from public.usage_plan_assignment where org_id = @org", ("org", org ?? Org));

    internal Task<long> CounterCountAsync(Guid? org = null) => ScalarAsync<long>(
        "select count(*) from public.quota_counter where org_id = @org", ("org", org ?? Org));

    /// <summary>The organization counter's used units of the current month.</summary>
    internal Task<decimal> UsedAsync() => ScalarAsync<decimal>(
        """
        select used from public.quota_counter
         where org_id = @org and project_id is null and metric = 'results'
           and period = to_char(now() at time zone 'UTC', 'YYYY-MM')
        """,
        ("org", Org));

    public void Dispose()
    {
        Tenant.Dispose();
        Client.Dispose();
        if (_ownsHost)
        {
            Host.Dispose();
        }
    }
}
