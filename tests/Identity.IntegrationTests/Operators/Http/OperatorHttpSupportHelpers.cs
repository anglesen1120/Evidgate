using System.Net;
using System.Text;
using System.Text.Json;
using Evidgate.Modules.Identity.Operators;
using Evidgate.Testing;
using Npgsql;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>One parsed support-grant answer: status, error code and the grant id when the call filed one.</summary>
internal sealed record SupportAnswer(HttpStatusCode Status, string Body, string? ErrorCode, Guid? GrantId);

/// <summary>Shared setup for the operator support-access HTTP tests.</summary>
internal static class OperatorHttpSupportHelpers
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static OperatorHttpTestHost CreateHost(
        DatabaseFixture fixture,
        bool withDataConnection = true,
        bool tenantSurface = true)
    {
        var extra = withDataConnection
            ? new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["EVIDGATE:Operator:DataConnectionString"] = fixture.OperatorConnectionString,
            }
            : null;
        return new OperatorHttpTestHost(fixture, extraConfiguration: extra, tenantSurface: tenantSurface);
    }

    internal static async Task<Guid> SeedOrgAsync(OperatorHttpTestHost host, string prefix)
    {
        var id = Guid.CreateVersion7();
        await host.ExecuteOwnerSqlAsync(
            "insert into public.organization (id, name, slug) values (@id, @name, @slug)",
            ("id", id), ("name", prefix), ("slug", Slug(prefix, id)));
        return id;
    }

    internal static async Task<Guid> SeedProjectAsync(OperatorHttpTestHost host, Guid org, string name)
    {
        var id = Guid.CreateVersion7();
        await host.ExecuteOwnerSqlAsync(
            """
            insert into public.project (id, org_id, name, slug, case_prefix)
            values (@id, @org, @name, @slug, @prefix)
            """,
            ("id", id), ("org", org), ("name", name), ("slug", Slug(name, id)),
            ("prefix", "P" + id.ToString("N")[^4..].ToUpperInvariant()));
        return id;
    }

    // The tail of a v7 id is its random part; the head is a timestamp that ids made together share.
    private static string Slug(string prefix, Guid id) => prefix.Replace('_', '-') + "-" + id.ToString("N")[^8..];

    internal static async Task<Guid> SeedGrantAsync(
        OperatorHttpTestHost host,
        Guid org,
        Guid operatorId,
        Guid[] projects,
        string state = "approved",
        string scope = "project:read",
        DateTimeOffset? expiresAt = null)
    {
        var id = Guid.CreateVersion7();
        var admin = Guid.CreateVersion7();
        var expires = state == "expired"
            ? DateTimeOffset.UtcNow.AddSeconds(-1)
            : expiresAt ?? DateTimeOffset.UtcNow.AddHours(1);
        object approvedBy = state == "requested" ? DBNull.Value : admin;
        object approvedAt = state == "requested" ? DBNull.Value : DateTimeOffset.UtcNow.AddMinutes(-1);
        object revokedAt = state == "revoked" ? DateTimeOffset.UtcNow.AddSeconds(-30) : DBNull.Value;
        await host.ExecuteSuperuserSqlAsync(
            """
            set session_replication_role = replica;
            insert into public."user" (id, email) values (@admin, @email);
            insert into public.support_grant
              (id, org_id, operator_user_id, scopes, project_ids, reason, approved_by, approved_at,
               expires_at, revoked_at, created_at)
            values (@id, @org, @operator, array[@scope], @projects, 'investigate', @approved_by,
                    @approved_at, @expires, @revoked_at, now() - interval '2 minutes')
            """,
            ("admin", admin), ("email", $"admin-{admin:N}@example.test"), ("id", id), ("org", org),
            ("operator", operatorId), ("scope", scope), ("projects", projects),
            ("approved_by", approvedBy), ("approved_at", approvedAt),
            ("expires", expires), ("revoked_at", revokedAt));
        return id;
    }

    internal static async Task<(HttpClient Client, SignedInOperator Signed)> SignInOperatorAsync(
        OperatorHttpTestHost host, string? subject = null)
    {
        var chosen = subject ?? "op-" + Guid.CreateVersion7().ToString("N");
        await host.SeedOperatorAsync(chosen);
        var client = host.CreateOperatorClient();
        var signed = await host.SignInAsync(client, chosen);
        return (client, signed);
    }

    internal static async Task<HttpResponseMessage> SendOperatorAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        SignedInOperator signed,
        string? body = null,
        string? idempotencyKey = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add("Cookie", signed.CookieHeader);
        if (method != HttpMethod.Get)
        {
            request.Headers.Add("Origin", OperatorHttpTestHost.Origin);
            request.Headers.Add("X-XSRF-TOKEN", signed.XsrfToken);
        }

        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        return await client.SendAsync(request, Token);
    }

    internal static async Task<SupportAnswer> FileAsync(
        HttpClient client,
        SignedInOperator signed,
        Guid org,
        Guid[] projects,
        string? idempotencyKey = null,
        string scope = "project:read",
        string reason = "investigate a support case",
        DateTimeOffset? expiresAt = null,
        string? rawBody = null)
    {
        var body = rawBody ?? JsonSerializer.Serialize(new
        {
            org_id = org,
            scopes = new[] { scope },
            project_ids = projects,
            reason,
            expires_at = expiresAt ?? DateTimeOffset.UtcNow.AddHours(1),
        });
        using var response = await SendOperatorAsync(
            client, HttpMethod.Post, "/internal/operator/support-grants", signed, body,
            idempotencyKey ?? Guid.CreateVersion7().ToString("D"));
        var text = await response.Content.ReadAsStringAsync(Token);
        using var document = text.Length == 0 ? null : JsonDocument.Parse(text);
        var code = document?.RootElement.TryGetProperty("error", out var error) == true
            ? error.GetProperty("code").GetString()
            : null;
        Guid? grant = document?.RootElement.TryGetProperty("id", out var id) == true ? id.GetGuid() : null;
        return new SupportAnswer(response.StatusCode, text, code, grant);
    }

    internal static async Task<HttpResponseMessage> GetProjectsAsync(
        HttpClient client, SignedInOperator signed, Guid org)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get, $"/internal/operator/orgs/{org:D}/projects");
        request.Headers.Add("Cookie", signed.CookieHeader);
        return await client.SendAsync(request, Token);
    }

    internal static async Task<HttpResponseMessage> ApproveAsync(
        HttpClient tenantClient, TenantSession admin, Guid grantId)
    {
        using var request = OperatorHttpTenantCredentials.Request(
            HttpMethod.Post, $"/v1/support-grants/{grantId:D}/approve", admin, null, mutation: true);
        return await tenantClient.SendAsync(request, Token);
    }

    internal static async Task<HttpResponseMessage> RevokeAsync(
        HttpClient tenantClient, TenantSession admin, Guid grantId)
    {
        using var request = OperatorHttpTenantCredentials.Request(
            HttpMethod.Post, $"/v1/support-grants/{grantId:D}/revoke", admin, null, mutation: true);
        return await tenantClient.SendAsync(request, Token);
    }

    internal static async Task<string?> ErrorCodeAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Token);
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        using var document = JsonDocument.Parse(body);
        return document.RootElement.TryGetProperty("error", out var error)
            ? error.GetProperty("code").GetString()
            : null;
    }

    internal static async Task<long> AuditCountAsync(
        OperatorHttpTestHost host, Guid org, string action = "support.read")
    {
        await using var connection = new NpgsqlConnection(host.Fixture.OwnerConnectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = "select count(*) from public.audit_log where org_id = @org and action = @action";
        command.Parameters.AddWithValue("org", org);
        command.Parameters.AddWithValue("action", action);
        return (long)(await command.ExecuteScalarAsync(Token))!;
    }

    internal static async Task<long> SupportReadAuditCountAsync(
        OperatorHttpTestHost host, Guid org, Guid grant, Guid operatorId)
    {
        await using var connection = new NpgsqlConnection(host.Fixture.OwnerConnectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            select count(*) from public.audit_log
             where org_id = @org and action = 'support.read'
               and actor_type = 'platform_operator' and actor_id = @operator::text
               and metadata->>'support_grant_id' = @grant
            """;
        command.Parameters.AddWithValue("org", org);
        command.Parameters.AddWithValue("operator", operatorId);
        command.Parameters.AddWithValue("grant", grant.ToString("D"));
        return (long)(await command.ExecuteScalarAsync(Token))!;
    }

    internal static async Task<long> SecurityEventCountAsync(
        OperatorHttpTestHost host, Guid org, string? action = null)
    {
        await using var connection = new NpgsqlConnection(host.Fixture.OwnerConnectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = action is null
            ? "select count(*) from public.security_event where org_id = @org and type = 'support_access'"
            : "select count(*) from public.security_event where org_id = @org and type = 'support_access' "
                + "and details->>'action' = @action";
        command.Parameters.AddWithValue("org", org);
        if (action is not null)
        {
            command.Parameters.AddWithValue("action", action);
        }
        return (long)(await command.ExecuteScalarAsync(Token))!;
    }

    internal static async Task<TenantSession> MemberWithOperatorIdentityAsync(
        OperatorHttpTestHost host,
        HttpClient tenantClient,
        Guid org,
        Guid project,
        string operatorSubject)
    {
        var admin = await host.SignInMemberAsync(tenantClient, org, project);
        await host.ExecuteOwnerSqlAsync(
            """
            delete from public.user_identity where user_id = @user and provider = 'google';
            insert into public.user_identity (id, user_id, provider, subject, email_at_provider)
            values (@id, @user, 'google', @subject, 'admin@example.test')
            """,
            ("id", Guid.CreateVersion7()), ("user", admin.UserId), ("subject", operatorSubject));
        return admin;
    }
}
