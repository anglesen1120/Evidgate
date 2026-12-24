using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Evidgate.Testing;
using Npgsql;
using Shouldly;
using Xunit;
using static Identity.IntegrationTests.Operators.Http.OperatorHttpSupportHelpers;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>One answer of the operator usage route: status, raw body and the support-access header.</summary>
internal sealed record UsageAnswer(HttpStatusCode Status, string Body, string? AccessHeader)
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

    /// <summary>The refusal body without the ids that differ per request, for a byte comparison.</summary>
    internal string WithoutRequestIds()
    {
        var node = JsonNode.Parse(Body)!;
        var error = node["error"]!.AsObject();
        error.Remove("request_id");
        error.Remove("trace_id");
        return node.ToJsonString();
    }
}

/// <summary>Reads of one metric of a usage answer; a key the server omits reads the same as a null.</summary>
internal static class UsageJson
{
    internal static Dictionary<string, JsonElement> Metrics(JsonElement root) =>
        root.GetProperty("metrics").EnumerateArray()
            .ToDictionary(metric => metric.GetProperty("metric").GetString()!, metric => metric.Clone(), StringComparer.Ordinal);

    internal static string? Text(JsonElement metric, string name) =>
        metric.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    internal static decimal? Number(JsonElement metric, string name) =>
        metric.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDecimal() : null;

    internal static DateTimeOffset? Instant(JsonElement metric, string name) =>
        Text(metric, name) is { } text ? DateTimeOffset.Parse(text, CultureInfo.InvariantCulture) : null;
}

/// <summary>
/// An organization with two projects, its tenant admin and a signed-in operator on one host. Counters, roll-ups,
/// plan assignments and grants are seeded straight into the database; reads go through the real routes.
/// </summary>
internal sealed class OperatorUsageWorld : IDisposable
{
    private OperatorUsageWorld(
        OperatorHttpTestHost host, HttpClient tenant, HttpClient client, SignedInOperator signed, Guid operatorId)
    {
        Host = host;
        Tenant = tenant;
        Client = client;
        Signed = signed;
        OperatorId = operatorId;
    }

    internal OperatorHttpTestHost Host { get; }

    internal HttpClient Tenant { get; }

    internal HttpClient Client { get; }

    internal SignedInOperator Signed { get; }

    internal Guid OperatorId { get; }

    internal Guid Org { get; private set; }

    internal Guid First { get; private set; }

    internal Guid Second { get; private set; }

    internal TenantSession Admin { get; private set; } = null!;

    /// <summary>The billing month the database names now, which both the tenant and the operator read name.</summary>
    internal string Period { get; private set; } = string.Empty;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static async Task<OperatorUsageWorld> CreateAsync(
        DatabaseFixture fixture, string prefix, string? operatorConnectionSuffix = null)
    {
        var extra = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["EVIDGATE:Operator:DataConnectionString"] = fixture.OperatorConnectionString + operatorConnectionSuffix,
        };
        var host = new OperatorHttpTestHost(fixture, extraConfiguration: extra, tenantSurface: true);
        var subject = "op-usage-" + Guid.CreateVersion7().ToString("N");
        var (client, signed) = await SignInOperatorAsync(host, subject);
        var world = new OperatorUsageWorld(host, host.CreateTenantClient(), client, signed, await host.OperatorIdAsync(subject));
        world.Org = await SeedOrgAsync(host, prefix);
        world.First = await SeedProjectAsync(host, world.Org, prefix + "-one");
        world.Second = await SeedProjectAsync(host, world.Org, prefix + "-two");
        world.Admin = await host.SignInMemberAsync(world.Tenant, world.Org, world.First);
        world.Period = await OwnerScalarAsync<string>("select to_char(now() at time zone 'UTC', 'YYYY-MM')", host);
        return world;
    }

    /// <summary>Another organization of the same host with one project, for cross-org and pool checks.</summary>
    internal async Task<(Guid Org, Guid Project)> AddOrgAsync(string prefix)
    {
        var org = await SeedOrgAsync(Host, prefix);
        return (org, await SeedProjectAsync(Host, org, prefix + "-project"));
    }

    /// <summary>Another signed-in operator and the id it holds.</summary>
    internal async Task<(HttpClient Client, SignedInOperator Signed, Guid Id)> AddOperatorAsync()
    {
        var subject = "op-usage-other-" + Guid.CreateVersion7().ToString("N");
        var (client, signed) = await SignInOperatorAsync(Host, subject);
        return (client, signed, await Host.OperatorIdAsync(subject));
    }

    /// <summary>An organization-level grant (no project) or a project grant, seeded in the given state.</summary>
    internal Task<Guid> GrantAsync(
        string state = "approved", string scope = "usage:read", Guid? holder = null, Guid? org = null,
        DateTimeOffset? expiresAt = null) =>
        SeedGrantAsync(
            Host, org ?? Org, holder ?? OperatorId, scope == "usage:read" ? [] : [First], state, scope, expiresAt);

    /// <summary>Files a request through the operator route and approves it through the tenant route.</summary>
    internal async Task<Guid> FileAndApproveAsync(string[] scopes, Guid[]? projects)
    {
        var filed = await FileScopesAsync(Client, Signed, Org, scopes, projects);
        filed.Status.ShouldBe(HttpStatusCode.Created, filed.Body);
        using var approved = await ApproveAsync(Tenant, Admin, filed.GrantId!.Value);
        approved.StatusCode.ShouldBe(HttpStatusCode.OK, await approved.Content.ReadAsStringAsync(Token));
        return filed.GrantId!.Value;
    }

    /// <summary>Files a support request naming several scopes; a null project list leaves the field out.</summary>
    internal static Task<SupportAnswer> FileScopesAsync(
        HttpClient client, SignedInOperator signed, Guid org, string[] scopes, Guid[]? projects, Guid? key = null)
    {
        var body = new JsonObject
        {
            ["org_id"] = org.ToString("D"),
            ["scopes"] = new JsonArray([.. scopes.Select(scope => (JsonNode?)scope)]),
            ["reason"] = "investigate a usage question",
            ["expires_at"] = DateTimeOffset.UtcNow.AddHours(1).ToString("O", CultureInfo.InvariantCulture),
        };
        if (projects is not null)
        {
            body["project_ids"] = new JsonArray([.. projects.Select(id => (JsonNode?)id.ToString("D"))]);
        }

        return FileAsync(client, signed, org, [], key?.ToString("D"), rawBody: body.ToJsonString());
    }

    internal async Task SeedCounterAsync(
        Guid? project, string metric, decimal used, decimal limit,
        DateTimeOffset? warnedAt = null, DateTimeOffset? blockedAt = null, Guid? org = null) =>
        await Host.ExecuteOwnerSqlAsync(
            """
            insert into public.quota_counter
              (id, org_id, project_id, period, metric, used, quota_limit, warned_at, blocked_at)
            values (uuidv7(), @org, @project, @period, @metric, @used, @limit, @warned, @blocked)
            """,
            ("org", org ?? Org), ("project", (object?)project ?? DBNull.Value), ("period", Period),
            ("metric", metric), ("used", used), ("limit", limit),
            ("warned", (object?)warnedAt ?? DBNull.Value), ("blocked", (object?)blockedAt ?? DBNull.Value));

    internal async Task SeedRollupAsync(Guid? project, string metric, decimal quantity, Guid? org = null) =>
        await Host.ExecuteOwnerSqlAsync(
            """
            insert into public.usage_rollup (id, org_id, project_id, period, metric, total_quantity, row_count, computed_at)
            values (uuidv7(), @org, @project, @period, @metric, @quantity, 1, now())
            """,
            ("org", org ?? Org), ("project", (object?)project ?? DBNull.Value), ("period", Period),
            ("metric", metric), ("quantity", quantity));

    /// <summary>Puts the organization on a new plan revision directly, as the superuser with triggers and references off.</summary>
    internal async Task AssignPlanAsync(long resultsLimit, Guid? org = null)
    {
        var revision = Guid.CreateVersion7();
        await Host.ExecuteSuperuserSqlAsync(
            """
            set session_replication_role = replica;
            insert into public.usage_plan_revision
              (id, code, seq, label, results_limit, ai_credit_limit_micro, actor_id)
            values (@revision, @code, 1, 'seeded', @limit, 0, uuidv7());
            insert into public.usage_plan_assignment
              (id, org_id, seq, plan_revision_id, results_limit, ai_credit_limit_micro, grant_id, operator_id,
               request_key, request_hash)
            select uuidv7(), @org, coalesce(max(a.seq), 0) + 1, @revision, @limit, 0, uuidv7(), @operator,
                   @code, decode(repeat('00', 32), 'hex')
              from public.usage_plan_assignment a where a.org_id = @org;
            """,
            ("revision", revision), ("code", "seed-" + revision.ToString("N")), ("limit", resultsLimit),
            ("org", org ?? Org), ("operator", OperatorId));
    }

    internal async Task<UsageAnswer> ReadUsageAsync(
        Guid? org = null, HttpClient? client = null, SignedInOperator? signed = null, string query = "")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/internal/operator/orgs/{org ?? Org:D}/usage{query}");
        request.Headers.Add("Cookie", (signed ?? Signed).CookieHeader);
        using var response = await (client ?? Client).SendAsync(request, Token);
        var access = response.Headers.TryGetValues("X-Evidgate-Support-Access", out var values) ? values.FirstOrDefault() : null;
        return new UsageAnswer(response.StatusCode, await response.Content.ReadAsStringAsync(Token), access);
    }

    /// <summary>The tenant's own summary of this organization, read as its admin.</summary>
    internal async Task<JsonElement> TenantSummaryAsync()
    {
        using var request = OperatorHttpTenantCredentials.Request(
            HttpMethod.Get, $"/v1/orgs/{Org:D}/usage/summary", Admin);
        using var response = await Tenant.SendAsync(request, Token);
        var body = await response.Content.ReadAsStringAsync(Token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body);
        using var document = JsonDocument.Parse(body);
        return document.RootElement.Clone();
    }

    /// <summary>Tenant audit rows of the successful usage reads made under one grant.</summary>
    internal Task<long> UsageReadAuditAsync(Guid grant, Guid? org = null) =>
        OwnerScalarAsync<long>(
            """
            select count(*) from public.audit_log
             where org_id = @org and action = 'support.read' and object_type = 'usage_summary'
               and actor_type = 'platform_operator' and metadata->>'support_grant_id' = @grant
            """,
            Host, ("org", org ?? Org), ("grant", grant.ToString("D")));

    internal static async Task<T> OwnerScalarAsync<T>(
        string sql, OperatorHttpTestHost host, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(host.Fixture.OwnerConnectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (T)(await command.ExecuteScalarAsync(Token))!;
    }

    public void Dispose()
    {
        Client.Dispose();
        Tenant.Dispose();
        Host.Dispose();
    }
}
